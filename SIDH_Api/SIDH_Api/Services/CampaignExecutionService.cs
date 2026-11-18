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
        private readonly ITemplateRenderer _renderer;
        private readonly ICampaignRecipientService _recipients;
        private readonly IFormLinkProtector _links;
        private readonly AppSettings _app;
        private readonly IAuditService _audit;
        private readonly ISuppressionService _suppressions;
        private readonly INumberFlagService _flags;
        private readonly CampaignRulesSettings _rules;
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
            ITemplateRenderer renderer,
            ICampaignRecipientService recipients,
            IFormLinkProtector links,
            IOptions<AppSettings> app,
            IAuditService audit,
            ISuppressionService suppressions,
            INumberFlagService flags,
            IOptions<CampaignRulesSettings> rules,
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
            _renderer = renderer;
            _recipients = recipients;
            _links = links;
            _app = app.Value;
            _audit = audit;
            _suppressions = suppressions;
            _flags = flags;
            _rules = rules.Value;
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
                // exactly one (Ozonetel reports only its configured template, so the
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
            // Ozonetel push applies. SMS and IVRS keep the plain selection below
            // until they are moved onto the audience service too.
            if (Is(channel, CampaignChannel.WhatsApp))
            {
                return await ExecuteWithAudienceAsync(campaign, request, userId, cancellationToken);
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

            return ServiceResult<CampaignExecutionResult>.Ok(result,
                $"Executed {channel} campaign: {result.Sent} sent, {result.Failed} failed of {result.TotalCandidates}.");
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

            await ExecuteWhatsAppAsync(campaign, targets, request, userId, result, cancellationToken);

            // Mark the campaign as running once dispatch has occurred.
            campaign.Status = CampaignStatus.Running;
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "ExecuteCampaign", nameof(Campaign), campaign.CampaignId.ToString(), cancellationToken);

            return ServiceResult<CampaignExecutionResult>.Ok(result,
                $"Executed {campaign.Channel} campaign: {result.Sent} sent, {result.Failed} failed of {result.TotalCandidates}.");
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while generating form links for campaign {CampaignId}.", campaignId);
                return ServiceResult<IReadOnlyList<GeneratedFormLink>>.Fail(
                    "Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            // Restrict to the campaign's target states, so a campaign scoped to (say)
            // Haryana never mints links for candidates it cannot target. Matching is
            // id-based — SIDH's state name is translated to its StateId here, since
            // the id is the unique key. No states configured = no restriction.
            HashSet<int> targetStateIds = (await _db.CampaignStates.AsNoTracking()
                    .Where(cs => cs.CampaignId == campaignId)
                    .Select(cs => cs.StateId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            IReadOnlyDictionary<string, int> stateIdByName = await _states.GetStateIdMapAsync(cancellationToken);

            // Prefer the id SIDH now reports directly; fall back to resolving the
            // state name for older payloads without one.
            IEnumerable<SidhCandidate> query = allCandidates
                .Where(c => targetStateIds.Count == 0
                            || (c.StateId is int direct && targetStateIds.Contains(direct))
                            || (c.StateId is null
                                && c.State is not null
                                && stateIdByName.TryGetValue(c.State.Trim(), out int sid)
                                && targetStateIds.Contains(sid)));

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
                await _recipients.EnsureRecipientAsync(campaignId, candidate.ReferenceId, userId, cancellationToken: cancellationToken);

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
            int templateId = campaign.SmsTemplateId!.Value;

            IReadOnlyDictionary<string, string> languageMap =
                await _smsTemplates.GetActiveLanguageMapAsync(templateId, cancellationToken);
            if (languageMap.Count == 0)
            {
                result.Failed = result.TotalCandidates;
                result.Sent = 0;
                return;
            }

            IReadOnlyDictionary<string, string?> stateLanguageMap =
                await _states.GetStateLanguageMapAsync(cancellationToken);

            // The campaign's target states (by name); empty = no state restriction.
            HashSet<string> targetStates = (await _db.CampaignStates.AsNoTracking()
                    .Where(cs => cs.CampaignId == campaign.CampaignId)
                    .Select(cs => cs.State.StateName)
                    .ToListAsync(cancellationToken))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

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
                .Where(c => targetStates.Count == 0 || (c.State is not null && targetStates.Contains(c.State)))
                .ToList();

            result.TotalCandidates = targets.Count;
            string baseUrl = (_app.PublicBaseUrl ?? string.Empty).TrimEnd('/');

            foreach (SidhCandidate candidate in targets)
            {
                // Resolve the candidate's language and the actual template variant used
                // (falling back to English), so the recipient records the language the
                // message was really sent in — the candidate form is shown in the same one.
                string language = ResolveLanguage(candidate.State, stateLanguageMap);
                string? content;
                string actualLanguage;
                if (languageMap.TryGetValue(language, out content))
                {
                    actualLanguage = language;
                }
                else if (languageMap.TryGetValue("en", out content))
                {
                    actualLanguage = "en";
                }
                else
                {
                    // No language template available for this candidate — still record
                    // the recipient (with the resolved language) but count it as failed.
                    await _recipients.EnsureRecipientAsync(
                        campaign.CampaignId, candidate.ReferenceId, userId, language, cancellationToken);
                    result.Failed++;
                    continue;
                }

                // Create/reuse the recipient (secure token) BEFORE rendering {{FormLink}}.
                RecipientHandle handle = await _recipients.EnsureRecipientAsync(
                    campaign.CampaignId, candidate.ReferenceId, userId, actualLanguage, cancellationToken);

                var variables = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
                {
                    [TemplateVariables.CandidateName] = candidate.FullName,
                    [TemplateVariables.State] = candidate.State,
                    [TemplateVariables.ReferenceId] = candidate.ReferenceId,
                    [TemplateVariables.Gender] = candidate.Gender,
                    [TemplateVariables.FormLink] = string.IsNullOrEmpty(baseUrl) ? string.Empty : $"{baseUrl}/form/{handle.Token}",
                };

                string message = _renderer.Render(content!, variables);

                ServiceResult<SmsLogResponse> send = await _sms.SendAsync(
                    new SendSmsRequest
                    {
                        CampaignId = campaign.CampaignId,
                        ReferenceId = candidate.ReferenceId,
                        Message = message,
                        ProviderId = request.ProviderId,
                    },
                    userId, cancellationToken);

                Tally(result, send.Success && send.Data is not null && !SmsStatus.IsFailed(send.Data.DeliveryStatus));
            }
        }

        /// <summary>Candidate language from the State table, defaulting to English.</summary>
        private static string ResolveLanguage(string? state, IReadOnlyDictionary<string, string?> stateLanguageMap)
        {
            if (!string.IsNullOrWhiteSpace(state)
                && stateLanguageMap.TryGetValue(state, out string? language)
                && !string.IsNullOrWhiteSpace(language))
            {
                return language;
            }

            return "en";
        }

        /// <summary>
        /// Personalized WhatsApp execution mirroring the SMS path: filter candidates to the
        /// campaign's target states, create a per-recipient secure token, and render each
        /// WhatsApp template parameter with the approved {{variables}} — so a parameter of
        /// "{{FormLink}}" carries the candidate's unique form link over WhatsApp too.
        /// </summary>
        private async Task ExecuteWhatsAppAsync(
            Campaign campaign, IReadOnlyList<SidhCandidate> targets, ExecuteCampaignRequest request,
            int userId, CampaignExecutionResult result, CancellationToken cancellationToken)
        {
            // Targets arrive already resolved by the audience service (states,
            // follow-up rule, hold-backs and opt-ins applied), so nothing is
            // re-fetched or re-filtered here.
            string baseUrl = (_app.PublicBaseUrl ?? string.Empty).TrimEnd('/');
            IReadOnlyList<string> baseParameters = request.Parameters ?? new List<string>();

            string templateLanguage = string.IsNullOrWhiteSpace(request.LanguageCode) ? "en" : request.LanguageCode.Trim();

            foreach (SidhCandidate candidate in targets)
            {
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
                        LanguageCode = request.LanguageCode,
                        Parameters = personalized,
                        ProviderId = request.ProviderId,
                    },
                    userId, cancellationToken);

                Tally(result, send.Success && send.Data is not null && !WhatsAppStatus.IsFailed(send.Data.DeliveryStatus));
            }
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
