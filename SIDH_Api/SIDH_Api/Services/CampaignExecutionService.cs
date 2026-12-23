using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Ivrs;
using SIDH_Api.DTOs.Sms;
using SIDH_Api.DTOs.WhatsApp;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Orchestrates a bulk campaign execution over a set of SIDH reference ids
    /// (the operator's selection, or every candidate when none is supplied). Each
    /// channel send resolves the candidate's number transiently from SIDH, creates
    /// a CampaignRecipient with a secure token, and stores no PII.
    /// </summary>
    public class CampaignExecutionService : ICampaignExecutionService
    {
        private const int MaxCandidates = 1000;

        private readonly SidhContext _db;
        private readonly ISidhCandidateService _sidh;
        private readonly ICampaignAudienceService _audience;
        private readonly ISmsService _sms;
        private readonly IWhatsAppService _whatsApp;
        private readonly IIvrsService _ivrs;
        private readonly ISmsTemplateService _smsTemplates;
        private readonly IStateService _states;
        private readonly ICampaignSkipService _skips;
        private readonly ITemplateRenderer _renderer;
        private readonly ICampaignRecipientService _recipients;
        private readonly IFormLinkProtector _links;
        private readonly AppSettings _app;
        private readonly IAuditService _audit;
        private readonly ISuppressionService _suppressions;
        private readonly INumberFlagService _flags;
        private readonly CampaignRulesSettings _rules;
        private readonly ISmsCampaignSender _smsSender;
        private readonly ISmsProviderResolver _smsProviders;
        private readonly ILogger<CampaignExecutionService> _logger;

        public CampaignExecutionService(
            SidhContext db,
            ISidhCandidateService sidh,
            ICampaignAudienceService audience,
            ISmsService sms,
            IWhatsAppService whatsApp,
            IIvrsService ivrs,
            ISmsTemplateService smsTemplates,
            IStateService states,
            ICampaignSkipService skips,
            ITemplateRenderer renderer,
            ICampaignRecipientService recipients,
            IFormLinkProtector links,
            IOptions<AppSettings> app,
            IAuditService audit,
            ISuppressionService suppressions,
            INumberFlagService flags,
            IOptions<CampaignRulesSettings> rules,
            ISmsCampaignSender smsSender,
            ISmsProviderResolver smsProviders,
            ILogger<CampaignExecutionService> logger)
        {
            _db = db;
            _sidh = sidh;
            _audience = audience;
            _sms = sms;
            _whatsApp = whatsApp;
            _ivrs = ivrs;
            _smsTemplates = smsTemplates;
            _states = states;
            _skips = skips;
            _renderer = renderer;
            _recipients = recipients;
            _links = links;
            _app = app.Value;
            _audit = audit;
            _suppressions = suppressions;
            _flags = flags;
            _rules = rules.Value;
            _smsSender = smsSender;
            _smsProviders = smsProviders;
            _logger = logger;
        }

        public async Task<ServiceResult<CampaignExecutionResult>> ExecuteAsync(
            int campaignId, ExecuteCampaignRequest request, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignExecutionResult>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            // Execute is the bulk send: a stopped, cancelled or completed campaign
            // must not be able to contact anybody through it, whatever the interface
            // currently offers (security assessment finding 14).
            if (!CampaignStatus.CanSend(campaign.Status))
            {
                _logger.LogWarning(
                    "Campaign execute refused: campaign {CampaignId} is {Status}.", campaignId, campaign.Status);
                return ServiceResult<CampaignExecutionResult>.Fail(
                    CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            // Why this campaign may contact people (lawful basis) and the rule that promotion needs consent.
            if (CampaignBasis.RunBlockedReason(campaign.LawfulBasis, campaign.MessageClass, _rules.RequireLawfulBasis) is { } blocked)
            {
                _logger.LogWarning("Campaign execute refused: campaign {CampaignId}: {Reason}", campaignId, blocked);
                return ServiceResult<CampaignExecutionResult>.Fail(blocked, StatusCodes.Status409Conflict);
            }

            string channel = campaign.Channel;

            // --- Channel-specific validation.
            if (Is(channel, CampaignChannel.Sms) && campaign.SmsTemplateId is null)
            {
                return ServiceResult<CampaignExecutionResult>.Fail(
                    "This SMS campaign has no template. Select an SMS template on the campaign first.", StatusCodes.Status400BadRequest);
            }
            if (Is(channel, CampaignChannel.WhatsApp) && string.IsNullOrWhiteSpace(request.TemplateName))
            {
                // No template chosen: fall back to the gateway's default when it offers
                // exactly one (Tata Tele reports only its configured template, so the
                // operator never has to pick). Meta / MSG91 list many, so an explicit
                // choice stays required there.
                ServiceResult<IReadOnlyList<WhatsAppTemplateResponse>> templates =
                    await _whatsApp.GetTemplatesAsync(request.ProviderId, cancellationToken);
                WhatsAppTemplateResponse? only =
                    templates.Success && templates.Data is { Count: 1 } ? templates.Data[0] : null;
                if (only is null)
                {
                    return ServiceResult<CampaignExecutionResult>.Fail(
                        "A template is required to execute a WhatsApp campaign.", StatusCodes.Status400BadRequest);
                }

                request.TemplateName = only.Name;
                if (string.IsNullOrWhiteSpace(request.LanguageCode))
                {
                    request.LanguageCode = only.LanguageCode;
                }
            }
            if (Is(channel, CampaignChannel.AgentAssisted))
            {
                return ServiceResult<CampaignExecutionResult>.Fail(
                    "AgentAssisted campaigns are not executed here. Use Push to dialer on the campaign page instead.",
                    StatusCodes.Status400BadRequest);
            }
            if (!Is(channel, CampaignChannel.Sms) && !Is(channel, CampaignChannel.WhatsApp) && !Is(channel, CampaignChannel.Ivrs))
            {
                return ServiceResult<CampaignExecutionResult>.Fail(
                    $"A '{channel}' campaign cannot be executed. Only SMS, WhatsApp and IVRS campaigns send communications.",
                    StatusCodes.Status400BadRequest);
            }

            // WhatsApp goes through the shared audience rules (follow-up series,
            // already-sent hold-back, earlier non-responders) — the same ones the
            // dialer push applies. SMS and IVRS keep the plain selection below
            // until they are moved onto the audience service too.
            if (Is(channel, CampaignChannel.WhatsApp))
            {
                return await ExecuteWithAudienceAsync(campaign, request, userId, cancellationToken);
            }

            // An SMS campaign's whole audience is sent by the background run (api/campaigns/{id}/runs), which applies
            // the target states and languages. Here "nobody chosen" would mean the first candidates of the whole country.
            if (Is(channel, CampaignChannel.Sms) && request.ReferenceIds is not { Count: > 0 })
            {
                return ServiceResult<CampaignExecutionResult>.Fail(SmsService.NoSelectionMessage, StatusCodes.Status400BadRequest);
            }

            // A gateway that takes files gets them from the background run: one by one here, each person would become a
            // separate campaign at Tata Tele.
            if (Is(channel, CampaignChannel.Sms)
                && (await _smsProviders.ResolveAsync(request.ProviderId, cancellationToken)).Provider is IBulkSmsProvider)
            {
                return ServiceResult<CampaignExecutionResult>.Fail(SmsService.UseCampaignPageMessage, StatusCodes.Status400BadRequest);
            }

            // --- Resolve the target reference ids: the operator's selection, or all
            // candidates from SIDH when none were supplied.
            List<string> targetRefs;
            if (request.ReferenceIds is { Count: > 0 })
            {
                targetRefs = request.ReferenceIds
                    .Where(r => !string.IsNullOrWhiteSpace(r))
                    .Select(r => r.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            else
            {
                try
                {
                    IReadOnlyList<SidhCandidate> all = await _sidh.GetCandidatesAsync(cancellationToken);
                    targetRefs = all.Select(c => c.ReferenceId).ToList();
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SIDH candidate fetch failed while executing campaign {CampaignId}.", campaignId);
                    return ServiceResult<CampaignExecutionResult>.Fail("Could not fetch candidates from SIDH.", StatusCodes.Status502BadGateway);
                }
            }

            // People who asked not to be contacted on this channel are never sent to, whoever picked them.
            HashSet<string> optedOut = await _suppressions.GetSuppressedAsync(
                SuppressionChannel.ForCampaign(channel), cancellationToken);
            int skippedOptedOut = targetRefs.Count(r => optedOut.Contains(r));
            if (skippedOptedOut > 0)
            {
                targetRefs = targetRefs.Where(r => !optedOut.Contains(r)).ToList();
            }

            // Nor to anyone whose number an agent found to be wrong: the message would reach someone else.
            Dictionary<string, DTOs.NumberFlags.NumberFlagInfo> wrongNumbers = await _flags.GetFlaggedAsync(
                SuppressionChannel.ForCampaign(channel), cancellationToken);
            int skippedWrongNumber = targetRefs.Count(r => wrongNumbers.ContainsKey(r));
            if (skippedWrongNumber > 0)
            {
                targetRefs = targetRefs.Where(r => !wrongNumbers.ContainsKey(r)).ToList();
            }

            if (targetRefs.Count == 0)
            {
                return ServiceResult<CampaignExecutionResult>.Fail(
                    skippedOptedOut + skippedWrongNumber > 0
                        ? "Everyone selected has asked not to be contacted on this channel or has a number flagged as wrong, so nothing was sent."
                        : "No candidates were selected.",
                    StatusCodes.Status400BadRequest);
            }

            if (targetRefs.Count > MaxCandidates)
            {
                _logger.LogWarning("Campaign {CampaignId}: capping execution at {Max} of {Total} candidates.",
                    campaignId, MaxCandidates, targetRefs.Count);
                targetRefs = targetRefs.Take(MaxCandidates).ToList();
            }

            var result = new CampaignExecutionResult { CampaignId = campaignId, Channel = channel, TotalCandidates = targetRefs.Count, ExcludedOptedOut = skippedOptedOut, ExcludedWrongNumber = skippedWrongNumber };

            if (Is(channel, CampaignChannel.Sms))
            {
                await ExecuteSmsAsync(campaign, targetRefs, request, userId, result, cancellationToken);
            }
            else // IVRS (WhatsApp returned above)
            {
                ServiceResult<CampaignExecutionResult>? ivrsFailure =
                    await ExecuteIvrsAsync(campaignId, targetRefs, request, userId, result, cancellationToken);
                if (ivrsFailure is not null)
                {
                    return ivrsFailure;
                }
            }

            // Mark the campaign as running once dispatch has occurred.
            campaign.Status = CampaignStatus.Running;
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "ExecuteCampaign", nameof(Campaign), campaignId.ToString(), cancellationToken);

            string summary = $"Executed {channel} campaign: {result.Sent} sent, {result.Failed} failed of {result.TotalCandidates}.";
            if (!string.IsNullOrEmpty(result.StoppedReason))
            {
                summary += $" Sending stopped early: {result.StoppedReason}";
            }

            return ServiceResult<CampaignExecutionResult>.Ok(result, summary);
        }

        /// <summary>
        /// Executes a channel whose targets come from the shared audience service:
        /// the campaign's states and follow-up rule applied, candidates it already
        /// reached held back unless ticked, earlier non-responders held back unless
        /// ticked. What the operator reviewed in the preview is exactly what is sent.
        /// </summary>
        private async Task<ServiceResult<CampaignExecutionResult>> ExecuteWithAudienceAsync(
            Campaign campaign, ExecuteCampaignRequest request, int userId, CancellationToken cancellationToken)
        {
            ResolvedAudience audience;
            try
            {
                audience = await _audience.ResolveAsync(campaign, request, cancellationToken);
            }
            catch (CandidatesLoadingException ex)
            {
                // Just after a restart the candidate list is still being read: say so rather than "could not reach SIDH".
                return ServiceResult<CampaignExecutionResult>.Fail(ex.Message, StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while executing campaign {CampaignId}.", campaign.CampaignId);
                return ServiceResult<CampaignExecutionResult>.Fail(
                    "Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            if (audience.Targets.Count == 0)
            {
                return ServiceResult<CampaignExecutionResult>.Fail(
                    audience.EmptyReason("send", "sent"), StatusCodes.Status400BadRequest);
            }

            List<SidhCandidate> targets = audience.Targets.Take(MaxCandidates).ToList();
            if (targets.Count < audience.Targets.Count)
            {
                _logger.LogWarning("Campaign {CampaignId}: capping execution at {Max} of {Total} candidates.",
                    campaign.CampaignId, MaxCandidates, audience.Targets.Count);
            }

            // Which language each candidate gets: their state's language where the template is approved in it, else
            // English. Checked with the provider once per language before anything is sent.
            WhatsAppLanguagePlan plan = await PlanWhatsAppLanguagesAsync(request, targets, cancellationToken);
            if (plan.Error is not null)
            {
                _logger.LogWarning("Campaign {CampaignId}: WhatsApp run not started: {Reason}", campaign.CampaignId, plan.Error);
                return ServiceResult<CampaignExecutionResult>.Fail(plan.Error, plan.ErrorStatus);
            }

            var result = new CampaignExecutionResult
            {
                CampaignId = campaign.CampaignId,
                Channel = campaign.Channel,
                TotalCandidates = targets.Count,
                ExcludedPending = audience.ExcludedPending,
                ExcludedAlreadySent = audience.ExcludedAlreadySent,
                ExcludedResponded = audience.RespondedHere,
                ExcludedOptedOut = audience.OptedOut,
                ExcludedWrongNumber = audience.ExcludedWrongNumber,
            };

            int noLanguage = await ExecuteWhatsAppAsync(campaign, targets, request, plan, userId, result, cancellationToken);

            // Mark the campaign as running once dispatch has occurred.
            campaign.Status = CampaignStatus.Running;
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "ExecuteCampaign", nameof(Campaign), campaign.CampaignId.ToString(), cancellationToken);

            string summary = $"Executed {campaign.Channel} campaign: {result.Sent} sent, {result.Failed} failed of {result.TotalCandidates}.";
            if (noLanguage > 0)
            {
                summary += $" {noLanguage} not sent because the template is not approved in their language or in English.";
            }

            if (!string.IsNullOrEmpty(result.StoppedReason))
            {
                summary += $" Sending stopped early: {result.StoppedReason}";
            }

            return ServiceResult<CampaignExecutionResult>.Ok(result, summary);
        }

        /// <summary>
        /// The language each candidate is sent in. <see cref="Approved"/> null means the provider cannot check
        /// templates, and everyone gets <see cref="FixedLanguage"/> as before.
        /// </summary>
        private sealed class WhatsAppLanguagePlan
        {
            public IReadOnlyDictionary<string, string?> StateLanguages { get; init; } =
                new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);

            public IReadOnlySet<string>? Approved { get; init; }

            public string FixedLanguage { get; init; } = "en";

            public string? Error { get; init; }

            public int ErrorStatus { get; init; } = StatusCodes.Status409Conflict;

            /// <summary>The language to send in, or null when the template is approved in neither theirs nor English.</summary>
            public string? For(SidhCandidate candidate)
            {
                if (Approved is null)
                {
                    return FixedLanguage;
                }

                string wanted = CandidateLanguage.Resolve(candidate, StateLanguages);
                return Approved.Contains(wanted) ? wanted
                    : Approved.Contains("en") ? "en"
                    : null;
            }
        }

        private async Task<WhatsAppLanguagePlan> PlanWhatsAppLanguagesAsync(
            ExecuteCampaignRequest request, IReadOnlyList<SidhCandidate> targets, CancellationToken cancellationToken)
        {
            string fixedLanguage = string.IsNullOrWhiteSpace(request.LanguageCode) ? "en" : request.LanguageCode.Trim();
            IReadOnlyDictionary<string, string?> stateLanguages = await _states.GetStateLanguageMapAsync(cancellationToken);

            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "en" };
            foreach (SidhCandidate candidate in targets)
            {
                wanted.Add(CandidateLanguage.Resolve(candidate, stateLanguages));
            }

            WhatsAppTemplateLanguages check = await _whatsApp.CheckTemplateLanguagesAsync(
                request.TemplateName!, wanted, request.ProviderId, cancellationToken);

            if (!check.Checked)
            {
                return new WhatsAppLanguagePlan { FixedLanguage = fixedLanguage };
            }

            if (check.HaltReason is not null)
            {
                return new WhatsAppLanguagePlan { Error = check.HaltReason, ErrorStatus = StatusCodes.Status503ServiceUnavailable };
            }

            if (check.Approved.Count == 0)
            {
                string detail = string.Join(", ", check.NotApproved.OrderBy(kv => kv.Key)
                    .Select(kv => string.IsNullOrWhiteSpace(kv.Value) ? kv.Key : $"{kv.Key}: {kv.Value}"));
                return new WhatsAppLanguagePlan
                {
                    Error = $"The WhatsApp template '{request.TemplateName}' is not approved in English or in the candidates' "
                            + $"languages ({detail}), so nothing was sent.",
                };
            }

            return new WhatsAppLanguagePlan { StateLanguages = stateLanguages, Approved = check.Approved, FixedLanguage = fixedLanguage };
        }

        public async Task<ServiceResult<IReadOnlyList<GeneratedFormLink>>> GenerateFormLinksAsync(
            int campaignId, GenerateFormLinksRequest request, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(
                    $"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            if (campaign.FormId is null)
            {
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(
                    "This campaign has no form attached — a form link cannot be generated. Attach a form first (Edit campaign).",
                    StatusCodes.Status400BadRequest);
            }

            // A link is a way of contacting the person, so it follows the same lawful-basis rule as a send.
            if (CampaignBasis.RunBlockedReason(campaign.LawfulBasis, campaign.MessageClass, _rules.RequireLawfulBasis) is { } linkBlocked)
            {
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(linkBlocked, StatusCodes.Status409Conflict);
            }

            string baseUrl = (_app.PublicBaseUrl ?? string.Empty).TrimEnd('/');
            if (string.IsNullOrEmpty(baseUrl))
            {
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(
                    "App:PublicBaseUrl is not configured.", StatusCodes.Status500InternalServerError);
            }

            IReadOnlyList<SidhCandidate> allCandidates;
            try
            {
                allCandidates = await _sidh.GetCandidatesAsync(cancellationToken);
            }
            catch (CandidatesLoadingException ex)
            {
                // Just after a restart the candidate list is still being read: say so rather than "could not reach SIDH".
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(ex.Message, StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while generating form links for campaign {CampaignId}.", campaignId);
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(
                    "Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            // Restrict to the campaign's target states and languages, so a campaign scoped to (say) Haryana never mints
            // links for candidates it cannot target. None configured = no restriction.
            CampaignTargeting targeting = await CampaignTargeting.LoadAsync(_db, _states, campaignId, cancellationToken);
            IEnumerable<SidhCandidate> query = allCandidates.Where(targeting.Matches);

            if (request.ReferenceIds is { Count: > 0 })
            {
                var whitelist = request.ReferenceIds
                    .Where(r => !string.IsNullOrWhiteSpace(r))
                    .Select(r => r.Trim())
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                query = query.Where(c => whitelist.Contains(c.ReferenceId));
            }

            // A link is a way of contacting the person (it is sent to them), so people who asked not to be
            // contacted on this campaign's channel get none.
            HashSet<string> linkOptedOut = await _suppressions.GetSuppressedAsync(
                SuppressionChannel.ForCampaign(campaign.Channel), cancellationToken);
            int linksSkippedOptedOut = query.Count(c => linkOptedOut.Contains(c.ReferenceId));
            query = query.Where(c => !linkOptedOut.Contains(c.ReferenceId));

            // Nor do people whose number is flagged as wrong: a link sent to that number reaches someone else.
            Dictionary<string, DTOs.NumberFlags.NumberFlagInfo> linkWrongNumbers = await _flags.GetFlaggedAsync(
                SuppressionChannel.ForCampaign(campaign.Channel), cancellationToken);
            int linksSkippedWrongNumber = query.Count(c => linkWrongNumbers.ContainsKey(c.ReferenceId));
            query = query.Where(c => !linkWrongNumbers.ContainsKey(c.ReferenceId));

            List<SidhCandidate> targets = query.Take(MaxCandidates).ToList();

            if (targets.Count == 0)
            {
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(
                    linksSkippedOptedOut + linksSkippedWrongNumber > 0
                        ? "Everyone selected has asked not to be contacted or has a number flagged as wrong, so no links were made."
                        : "No matching candidates were found in SIDH.",
                    StatusCodes.Status400BadRequest);
            }

            var links = new List<GeneratedFormLink>(targets.Count);
            var minted = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (SidhCandidate candidate in targets)
            {
                // Recipient (secure token) is still created so submissions, the recipient
                // list, and the completion dashboard all work exactly as for sent campaigns.
                // With the candidate's language (preferred, else their state's, else English), so either link opens the form in it.
                await _recipients.EnsureRecipientAsync(
                    campaignId, candidate.ReferenceId, userId, targeting.LanguageOf(candidate), cancellationToken);

                // Channel sealed into the link: a submission reports the channel the
                // link was minted for, regardless of later campaign edits.
                // Two codes rather than one plus a "?src=agent" suffix — the agent
                // marker is sealed inside the encrypted payload, so it cannot be
                // forged by editing the URL and the value stays alphanumeric.
                string encoded = _links.Protect(
                    campaignId, candidate.ReferenceId, campaign.Channel, isAgent: false);
                string agentEncoded = _links.Protect(
                    campaignId, candidate.ReferenceId, campaign.Channel, isAgent: true);

                minted[candidate.ReferenceId] = encoded;
                links.Add(new GeneratedFormLink
                {
                    ReferenceId = candidate.ReferenceId,
                    Name = candidate.FullName,
                    CandidateUrl = $"{baseUrl}/form/{encoded}",
                    AgentUrl = $"{baseUrl}/form/{agentEncoded}",
                });
            }

            // Keep the link that was handed out, so the recipients panel can show what
            // the operator actually distributed. Protect() re-mints a different string
            // every call, so this is the only record of the link now in circulation.
            List<string> mintedReferences = minted.Keys.ToList();
            List<CampaignRecipient> rows = await _db.CampaignRecipients
                .Where(r => r.CampaignId == campaignId && mintedReferences.Contains(r.ReferenceId))
                .ToListAsync(cancellationToken);
            foreach (CampaignRecipient row in rows)
            {
                if (minted.TryGetValue(row.ReferenceId, out string? code))
                {
                    row.FormLinkCode = code;
                }
            }
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "GenerateFormLinks", nameof(Campaign), campaignId.ToString(), cancellationToken);
            _logger.LogInformation("Generated {Count} form link(s) for campaign {CampaignId}.", links.Count, campaignId);

            return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Ok(
                links, $"Generated {links.Count} form link(s).");
        }

        /// <summary>
        /// Personalized, multilingual SMS execution: filter candidates to the campaign's
        /// target states, resolve each candidate's language from the State table, load the
        /// matching template language variant, replace approved {{variables}}, and send.
        /// </summary>
        private async Task ExecuteSmsAsync(
            Campaign campaign, IReadOnlyList<string> referenceIds, ExecuteCampaignRequest request,
            int userId, CampaignExecutionResult result, CancellationToken cancellationToken)
        {
            SmsSendPlan? plan = await _smsSender.PlanAsync(campaign, cancellationToken);
            if (plan is null)
            {
                result.Failed = result.TotalCandidates;
                result.Sent = 0;
                return;
            }

            // The campaign's target states and languages; none = no restriction.
            CampaignTargeting targeting = await CampaignTargeting.LoadAsync(_db, _states, campaign.CampaignId, cancellationToken);

            IReadOnlyList<SidhCandidate> allCandidates;
            try
            {
                allCandidates = await _sidh.GetCandidatesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed during SMS execution of campaign {CampaignId}.", campaign.CampaignId);
                result.Failed = result.TotalCandidates;
                return;
            }

            var refWhitelist = referenceIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<SidhCandidate> targets = allCandidates
                .Where(c => refWhitelist.Contains(c.ReferenceId))
                .Where(targeting.Matches)
                .ToList();

            result.TotalCandidates = targets.Count;
            var skipped = new List<SkipEntry>();
            try
            {
                await SendAllAsync();
            }
            finally
            {
                await _skips.RecordAsync(campaign.CampaignId, campaign.Channel, skipped, CancellationToken.None);
            }

            async Task SendAllAsync()
            {
                foreach (SidhCandidate candidate in targets)
                {
                    SmsSendOutcome outcome = await _smsSender.SendAsync(plan, candidate, request.ProviderId, userId, cancellationToken);
                    if (outcome.Kind != SmsSendOutcomeKind.Sent)
                    {
                        skipped.Add(new SkipEntry(candidate.ReferenceId, outcome.Skip ?? SkipReason.NotSent, outcome.Reason, candidate.StateId));
                    }

                    // The gateway refused for a reason every following message would hit too (key, credit, template): stop
                    // here rather than fail the rest one by one. A later run of the campaign continues with those not sent.
                    if (outcome.Kind == SmsSendOutcomeKind.Halted)
                    {
                        result.Failed++;
                        result.StoppedReason = outcome.Reason;
                        _logger.LogError("Campaign {CampaignId}: SMS sending stopped after {Done} of {Total}: {Reason}",
                            campaign.CampaignId, result.Sent + result.Failed, targets.Count, outcome.Reason);
                        return;
                    }

                    Tally(result, outcome.Kind == SmsSendOutcomeKind.Sent);
                }
            }
        }

        /// <summary>Candidate language from the State table, defaulting to English.</summary>
        /// <summary>
        /// Personalized WhatsApp execution mirroring the SMS path: each candidate in their state's language where the
        /// template is approved in it (else English, see <see cref="WhatsAppLanguagePlan"/>), a per-recipient secure
        /// token, and each template parameter rendered with the approved {{variables}}. Stops early when the gateway
        /// says every following message would fail too. Returns how many were not sent for want of an approved language.
        /// </summary>
        private async Task<int> ExecuteWhatsAppAsync(
            Campaign campaign, IReadOnlyList<SidhCandidate> targets, ExecuteCampaignRequest request,
            WhatsAppLanguagePlan plan, int userId, CampaignExecutionResult result, CancellationToken cancellationToken)
        {
            // Targets arrive already resolved by the audience service (states,
            // follow-up rule, hold-backs and opt-ins applied), so nothing is
            // re-fetched or re-filtered here.
            string baseUrl = (_app.PublicBaseUrl ?? string.Empty).TrimEnd('/');
            IReadOnlyList<string> baseParameters = request.Parameters ?? new List<string>();
            int noLanguage = 0;

            foreach (SidhCandidate candidate in targets)
            {
                string? templateLanguage = plan.For(candidate);
                if (templateLanguage is null)
                {
                    // No recipient row is made, so the next run picks them up once the template is approved.
                    noLanguage++;
                    result.Failed++;
                    continue;
                }

                // Create/reuse the recipient (secure token) BEFORE rendering {{FormLink}},
                // recording the template language so the form can match it.
                RecipientHandle handle = await _recipients.EnsureRecipientAsync(
                    campaign.CampaignId, candidate.ReferenceId, userId, templateLanguage, cancellationToken);

                var variables = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    [TemplateVariables.CandidateName] = candidate.FullName,
                    [TemplateVariables.State] = candidate.State,
                    [TemplateVariables.ReferenceId] = candidate.ReferenceId,
                    [TemplateVariables.Gender] = candidate.Gender,
                    [TemplateVariables.FormLink] = string.IsNullOrEmpty(baseUrl) ? string.Empty : $"{baseUrl}/form/{handle.Token}",
                };

                // Render each template parameter per candidate so {{FormLink}} and other
                // approved variables resolve to this recipient's values.
                List<string> personalized = baseParameters
                    .Select(p => _renderer.Render(p ?? string.Empty, variables))
                    .ToList();

                ServiceResult<WhatsAppMessageResponse> send = await _whatsApp.SendAsync(
                    new SendWhatsAppMessageRequest
                    {
                        CampaignId = campaign.CampaignId,
                        ReferenceId = candidate.ReferenceId,
                        TemplateName = request.TemplateName!,
                        LanguageCode = templateLanguage,
                        Parameters = personalized,
                        ProviderId = request.ProviderId,
                    },
                    userId, cancellationToken);

                // Token, account, template or rate-limit trouble: the rest would fail the same way. A later run of the
                // campaign continues with those not sent.
                if (send.StatusCode == WhatsAppService.ProviderHaltedStatus)
                {
                    result.Failed++;
                    result.StoppedReason = send.Message;
                    _logger.LogError("Campaign {CampaignId}: WhatsApp sending stopped after {Done} of {Total}: {Reason}",
                        campaign.CampaignId, result.Sent + result.Failed, targets.Count, send.Message);
                    return noLanguage;
                }

                Tally(result, send.Success && send.Data is not null && !WhatsAppStatus.IsFailed(send.Data.DeliveryStatus));
            }

            return noLanguage;
        }

        private async Task<ServiceResult<CampaignExecutionResult>?> ExecuteIvrsAsync(
            int campaignId, IReadOnlyList<string> referenceIds, ExecuteCampaignRequest request,
            int userId, CampaignExecutionResult result, CancellationToken cancellationToken)
        {
            ServiceResult<CreateCallCampaignResponse> calls = await _ivrs.CreateCallCampaignAsync(
                new CreateCallCampaignRequest
                {
                    CampaignId = campaignId,
                    ProviderId = request.ProviderId,
                    Recipients = referenceIds.Select(r => new CallRecipientInput { ReferenceId = r }).ToList(),
                },
                userId, cancellationToken);

            if (!calls.Success || calls.Data is null)
            {
                return ServiceResult<CampaignExecutionResult>.Fail(calls.Message, calls.StatusCode);
            }

            result.TotalCandidates = calls.Data.TotalRequested;
            result.Sent = calls.Data.Initiated;
            result.Failed = calls.Data.Failed;
            return null;
        }

        private static void Tally(CampaignExecutionResult result, bool ok)
        {
            if (ok)
            {
                result.Sent++;
            }
            else
            {
                result.Failed++;
            }
        }

        private static bool Is(string channel, string expected) =>
            string.Equals(channel, expected, StringComparison.OrdinalIgnoreCase);
    }
}
