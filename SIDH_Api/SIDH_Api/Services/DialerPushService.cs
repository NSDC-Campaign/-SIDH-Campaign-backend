using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Dialer;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Bridges a SIDH campaign to its campaign in the outbound dialer (Tata Smartflo): resolves candidates from SIDH,
    /// mints each one's personalized form URLs, and uploads phone + URLs in throttled batches. The dialer's agents
    /// then call the candidates and open the agent URL during the call.
    ///
    /// Candidate PII never lands in our database: the phone number and name are used
    /// in memory to build the upload row, and only the opaque ReferenceId/token are
    /// persisted.
    /// </summary>
    public class DialerPushService : IDialerPushService
    {
        /// <summary>The most candidates one push call can be set to send (Dialer:PushChunkSize, default 1000).</summary>
        public const int MaxPushChunkSize = 5000;

        private readonly int _chunkSize;
        private const string StatusQueued = "Queued"; // a recipient handed to the dialer
        private const string StatusCompleted = "Completed";
        private const string StatusFailed = "Failed";

        private readonly SidhContext _db;
        private readonly ICampaignAudienceService _audience;
        private readonly ICampaignRecipientService _recipients;
        private readonly IFormLinkProtector _links;
        private readonly IDialerClient _dialer;
        private readonly AppSettings _app;
        private readonly IAuditService _audit;
        private readonly CampaignRulesSettings _rules;
        private readonly IStateService _states;
        private readonly ICampaignSkipService _skips;
        private readonly ILogger<DialerPushService> _logger;

        public DialerPushService(
            SidhContext db,
            ICampaignAudienceService audience,
            ICampaignRecipientService recipients,
            IFormLinkProtector links,
            IDialerClient dialer,
            IOptions<AppSettings> app,
            IAuditService audit,
            IOptions<CampaignRulesSettings> rules,
            IOptions<DialerSettings> dialerSettings,
            IStateService states,
            ICampaignSkipService skips,
            ILogger<DialerPushService> logger)
        {
            _db = db;
            _audience = audience;
            _recipients = recipients;
            _links = links;
            _dialer = dialer;
            _app = app.Value;
            _audit = audit;
            _rules = rules.Value;
            _states = states;
            _skips = skips;
            _chunkSize = Math.Clamp(dialerSettings.Value.PushChunkSize, 100, MaxPushChunkSize);
            _logger = logger;
        }

        public async Task<ServiceResult<DialerPushResult>> PushAsync(
            int campaignId, DialerPushRequest request, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<DialerPushResult>.Fail(
                    $"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            // A WhatsApp campaign is sent by this app itself (one send per candidate via /execute); it never goes
            // through the dialer.
            if (string.Equals(campaign.Channel, CampaignChannel.WhatsApp, StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<DialerPushResult>.Fail(
                    "WhatsApp campaigns are sent directly through the WhatsApp API, not pushed to the dialer. Use Execute (Send WhatsApp) instead.",
                    StatusCodes.Status400BadRequest);
            }

            if (campaign.FormId is null)
            {
                return ServiceResult<DialerPushResult>.Fail(
                    "This campaign has no form attached, so a form link cannot be generated. Attach a form first (Edit campaign).",
                    StatusCodes.Status400BadRequest);
            }

            if (string.IsNullOrWhiteSpace(campaign.DialerCampaignName))
            {
                return ServiceResult<DialerPushResult>.Fail(
                    $"This campaign has no dialer campaign set. Enter {_dialer.CampaignReferenceHelp} (Edit campaign).",
                    StatusCodes.Status400BadRequest);
            }

            if (!_dialer.IsConfigured)
            {
                // A server setting is missing, not a fault in the request: 503, with what to ask for.
                return ServiceResult<DialerPushResult>.Fail(
                    $"The dialer is not set up on the server ({_dialer.ProviderName} API token missing). Ask an administrator to set it.",
                    StatusCodes.Status503ServiceUnavailable);
            }

            // Pushing hands candidates to a dialler that will contact them, so a
            // stopped or completed campaign must be refused here exactly as the
            // direct send paths are (security assessment finding 14).
            if (!CampaignStatus.CanSend(campaign.Status))
            {
                _logger.LogWarning(
                    "Dialer push refused: campaign {CampaignId} is {Status}.", campaignId, campaign.Status);
                return ServiceResult<DialerPushResult>.Fail(
                    CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            // Why this campaign may contact people (lawful basis) and the rule that promotion needs consent.
            if (CampaignBasis.RunBlockedReason(campaign.LawfulBasis, campaign.MessageClass, _rules.RequireLawfulBasis) is { } blocked)
            {
                _logger.LogWarning("Dialer push refused: campaign {CampaignId}: {Reason}", campaignId, blocked);
                return ServiceResult<DialerPushResult>.Fail(blocked, StatusCodes.Status409Conflict);
            }

            // Nothing ticked pushes nobody: the operator either ticks candidates or chooses "Select all" in the picker.
            // (An empty selection used to mean everyone, which one careless click could turn into lakhs of calls.)
            if (!request.SelectAll && (request.ReferenceIds is null || request.ReferenceIds.All(string.IsNullOrWhiteSpace)))
            {
                return ServiceResult<DialerPushResult>.Fail(
                    "Select the candidates to push, or choose \"Select all\" in the candidate list.", StatusCodes.Status400BadRequest);
            }

            // --- Targeting: the shared audience rules, identical to the preview, so
            // what the operator reviewed is exactly what gets pushed.
            ResolvedAudience audience;
            try
            {
                audience = await _audience.ResolveAsync(campaign, request, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while pushing campaign {CampaignId} to the dialer.", campaignId);
                return ServiceResult<DialerPushResult>.Fail(
                    "Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            List<SidhCandidate> targets = audience.Targets;
            if (targets.Count == 0)
            {
                await _skips.RecordAsync(campaignId, campaign.Channel, audience.SkippedEntries(), cancellationToken);
                return ServiceResult<DialerPushResult>.Fail(
                    audience.EmptyReason("push", "pushed to the dialer"), StatusCodes.Status400BadRequest);
            }

            // "Select all": one chunk per call. Candidates with a number go first, so people SIDH has no number for can
            // never fill a chunk and stall the rest; the page calls again until nothing remains. Those already pushed
            // drop out of the audience by themselves (held back as "already pushed"), so each call takes the next chunk.
            int remaining = 0;
            // Who this push leaves out, and why, for the campaign's Skipped list.
            List<SkipEntry> skipped = audience.SkippedEntries();

            int noPhoneInAudience = 0;
            if (request.SelectAll)
            {
                List<SidhCandidate> reachable = targets.Where(c => !string.IsNullOrWhiteSpace(c.MobileNumber)).ToList();
                noPhoneInAudience = targets.Count - reachable.Count;
                skipped.AddRange(targets.Where(c => string.IsNullOrWhiteSpace(c.MobileNumber))
                    .Select(c => new SkipEntry(c.ReferenceId, SkipReason.NoMobile, null, c.StateId)));
                targets = reachable.Take(_chunkSize).ToList();
                remaining = reachable.Count - targets.Count;
            }

            // --- Build one upload row per reachable candidate.
            var result = new DialerPushResult
            {
                CampaignId = campaignId,
                DialerCampaignName = campaign.DialerCampaignName,
                TotalCandidates = targets.Count,
                ExcludedPending = audience.ExcludedPending,
                ExcludedAlreadyPushed = audience.ExcludedAlreadySent,
                ExcludedResponded = audience.RespondedHere,
                ExcludedOptedOut = audience.OptedOut,
                ExcludedWrongNumber = audience.ExcludedWrongNumber,
                Remaining = remaining,
                ChunkSize = _chunkSize,
                SkippedNoPhone = noPhoneInAudience,
            };

            // Recipients (secure tokens) exist before the data leaves us, so a submission from either link reconciles to
            // this campaign. Created for the whole chunk at once: one lookup and one insert, not two trips per person.
            // Each person's language (preferred, else their state's, else English) is saved too, so the form opens in it,
            // for the candidate's link and the agent's alike.
            List<SidhCandidate> withPhone = targets.Where(c => !string.IsNullOrWhiteSpace(c.MobileNumber)).ToList();
            IReadOnlyDictionary<string, string?> stateLanguages = await _states.GetStateLanguageMapAsync(cancellationToken);
            var languages = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (SidhCandidate c in withPhone)
            {
                languages[c.ReferenceId] = CandidateLanguage.Resolve(c, stateLanguages);
            }

            await _recipients.EnsureRecipientsAsync(
                campaignId,
                withPhone.Select(c => c.ReferenceId).ToList(),
                userId,
                languages,
                cancellationToken);

            // Each person's 12-character short code (the same one their SMS link uses), for the candidate link.
            Dictionary<string, string> shortCodes = await ShortCodesAsync(
                campaignId, withPhone.Select(c => c.ReferenceId).ToList(), cancellationToken);

            var leads = new List<DialerLead>(targets.Count);
            foreach (SidhCandidate candidate in targets)
            {
                if (string.IsNullOrWhiteSpace(candidate.MobileNumber))
                {
                    // Nothing for the dialer to call.
                    result.SkippedNoPhone++;
                    skipped.Add(new SkipEntry(candidate.ReferenceId, SkipReason.NoMobile, null, candidate.StateId));
                    continue;
                }

                // The campaign's channel is sealed into the link, so a submission
                // reports the channel it was actually delivered on even if the
                // campaign is edited afterwards.
                // Two independent codes, not one code plus a "?src=agent" suffix: sealing the agent marker inside the
                // encrypted payload stops a candidate appending it to their own link to have the submission recorded as
                // agent-assisted. Each code is purely alphanumeric; the dialer gets it as a full link (FormLinkBase + code).
                // The candidate link is the short code (nsdcpmkvy4.in/form/k7m2xq9bh4tw), as in SMS; the campaign's own
                // channel is recorded for it. People added before short codes existed keep the encrypted link. The agent
                // link stays encrypted, because the agent marker must be sealed inside it.
                string candidateUrl = shortCodes.TryGetValue(candidate.ReferenceId, out string? shortCode)
                    ? shortCode
                    : _links.Protect(campaignId, candidate.ReferenceId, campaign.Channel, isAgent: false);
                string agentUrl = _links.Protect(
                    campaignId, candidate.ReferenceId, campaign.Channel, isAgent: true);

                // The candidate's name is not sent: only the number, the reference ID and the two form links.
                leads.Add(new DialerLead
                {
                    ReferenceId = candidate.ReferenceId,
                    PhoneNumber = candidate.MobileNumber,
                    CandidateUrl = candidateUrl,
                    // The dialer shows the agent link on the agent's screen.
                    AgentUrl = agentUrl,
                });
            }

            Dictionary<string, int?> stateOf = targets
                .GroupBy(c => c.ReferenceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().StateId, StringComparer.OrdinalIgnoreCase);

            if (leads.Count == 0)
            {
                await _skips.RecordAsync(campaignId, campaign.Channel, skipped, cancellationToken);
                return ServiceResult<DialerPushResult>.Fail(
                    "None of the matched candidates has a reachable number in SIDH.", StatusCodes.Status400BadRequest);
            }

            // --- Upload in batches, respecting the dialer's request limit.
            int batchSize = _dialer.BatchSize;
            TimeSpan gap = _dialer.MinimumGap;
            string? providerNote = null;

            for (int i = 0; i < leads.Count; i += batchSize)
            {
                if (i > 0)
                {
                    // The provider's documented request limit; exceeding it is rejected outright.
                    await Task.Delay(gap, cancellationToken);
                }

                List<DialerLead> batch = leads.Skip(i).Take(batchSize).ToList();
                DialerUploadResult upload = await _dialer.UploadBatchAsync(new DialerBatch
                {
                    CampaignId = campaignId,
                    CampaignName = campaign.CampaignName,
                    ProviderCampaign = campaign.DialerCampaignName,
                    Leads = batch,
                    FormLinkBase = string.IsNullOrWhiteSpace(_app.PublicBaseUrl) ? null : _app.PublicBaseUrl.TrimEnd('/') + "/form/",
                }, cancellationToken);
                providerNote = upload.Note ?? providerNote;

                var record = new DialerUpload
                {
                    CampaignId = campaignId,
                    DialerCampaignName = campaign.DialerCampaignName,
                    TransactionId = upload.TransactionId,
                    Status = upload.Success ? StatusCompleted : StatusFailed,
                    TotalRows = batch.Count,
                    ErrorMessage = upload.Success ? null : Truncate(upload.ErrorMessage, 1000),
                    CreatedDate = DateTime.UtcNow,
                    CompletedDate = DateTime.UtcNow,
                    NumbersProcessed = upload.Success ? batch.Count : null,
                    CreatedBy = userId > 0 ? userId : null,
                };

                _db.DialerUploads.Add(record);
                await _db.SaveChangesAsync(cancellationToken);

                if (upload.Success)
                {
                    result.QueuedRows += batch.Count;

                    // Mark the batch as handed over. This is the only record that
                    // the dialer actually accepted a candidate — the recipient row
                    // itself was written earlier, before anything left — so a failed
                    // batch stays unstamped and can be pushed again freely.
                    await MarkBatchQueuedAsync(campaignId, batch, cancellationToken);
                }
                else
                {
                    result.FailedRows += batch.Count;
                    string why = Truncate(upload.ErrorMessage, 300) ?? "The dialer refused the batch.";
                    skipped.AddRange(batch.Select(l => new SkipEntry(l.ReferenceId, SkipReason.SendFailed, why, stateOf.GetValueOrDefault(l.ReferenceId))));
                }

                result.Uploads.Add(Map(record));
            }

            await _skips.RecordAsync(campaignId, campaign.Channel, skipped, cancellationToken);
            await _audit.LogAsync(userId, "PushCampaignToDialer", nameof(Campaign), campaignId.ToString(), cancellationToken);
            _logger.LogInformation(
                "Pushed campaign {CampaignId} to {Dialer} campaign {DialerCampaign}: {Queued} queued, {Failed} failed, {Skipped} skipped (no phone).",
                campaignId, _dialer.ProviderName, campaign.DialerCampaignName, result.QueuedRows, result.FailedRows, result.SkippedNoPhone);

            result.ProviderNote = providerNote;

            string message = result.FailedRows == 0
                ? $"Queued {result.QueuedRows} candidate(s) with {_dialer.ProviderName}."
                : $"Queued {result.QueuedRows}, failed {result.FailedRows} of {leads.Count} row(s).";

            return ServiceResult<DialerPushResult>.Ok(result, message);
        }

        public Task<ServiceResult<CampaignPushPreview>> GetPushPreviewAsync(
            int campaignId, DialerPushRequest request, CancellationToken cancellationToken = default)
        {
            // The review step is channel-neutral; kept here so the existing
            // push-preview route keeps working for older clients.
            return _audience.GetPreviewAsync(campaignId, request, cancellationToken);
        }

        public async Task<ServiceResult<IReadOnlyList<DialerUploadResponse>>> GetUploadsAsync(
            int campaignId, CancellationToken cancellationToken = default)
        {
            List<DialerUpload> uploads = await _db.DialerUploads.AsNoTracking()
                .Where(u => u.CampaignId == campaignId)
                .OrderByDescending(u => u.CreatedDate)
                .Take(50)
                .ToListAsync(cancellationToken);

            IReadOnlyList<DialerUploadResponse> items = uploads.Select(Map).ToList();
            return ServiceResult<IReadOnlyList<DialerUploadResponse>>.Ok(items);
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>The short codes (see <see cref="ShortLinkCode"/>) of these people in this campaign, by reference ID.</summary>
        private async Task<Dictionary<string, string>> ShortCodesAsync(
            int campaignId, IReadOnlyList<string> references, CancellationToken cancellationToken)
        {
            var codes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string[] slice in references.Distinct(StringComparer.OrdinalIgnoreCase).Chunk(1000))
            {
                var rows = await _db.CampaignRecipients.AsNoTracking()
                    .Where(r => r.CampaignId == campaignId && slice.Contains(r.ReferenceId))
                    .Select(r => new { r.ReferenceId, r.Token })
                    .ToListAsync(cancellationToken);
                foreach (var row in rows.Where(r => ShortLinkCode.IsShortCode(r.Token)))
                {
                    codes[row.ReferenceId] = row.Token;
                }
            }

            return codes;
        }

        /// <summary>
        /// Records that the dialer took these candidates: DeliveryStatus becomes Queued,
        /// SentDate is stamped, and the link they were given is kept. Until this runs
        /// a recipient row only means "a link was minted for them", which is why a
        /// re-push is judged on SentDate.
        /// </summary>
        private async Task MarkBatchQueuedAsync(
            int campaignId, IReadOnlyList<DialerLead> batch, CancellationToken cancellationToken)
        {
            List<string> references = batch.Select(l => l.ReferenceId).ToList();

            // Last-wins rather than ToDictionary: a duplicate reference inside one
            // batch must not throw away the whole push.
            Dictionary<string, string> codes = batch
                .GroupBy(l => l.ReferenceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last().CandidateUrl, StringComparer.OrdinalIgnoreCase);

            List<CampaignRecipient> rows = await _db.CampaignRecipients
                .Where(r => r.CampaignId == campaignId && references.Contains(r.ReferenceId))
                .ToListAsync(cancellationToken);

            DateTime now = DateTime.UtcNow;
            foreach (CampaignRecipient row in rows)
            {
                row.DeliveryStatus = StatusQueued;
                row.SentDate = now;

                // The link the candidate will actually receive. Recorded only once
                // the dialer has accepted the batch, so a rejected push leaves no
                // trace of a link nobody was ever given. A deliberate re-push mints
                // a new one and overwrites this — the latest is the live link.
                if (codes.TryGetValue(row.ReferenceId, out string? code))
                {
                    row.FormLinkCode = code;
                }
            }

            await _db.SaveChangesAsync(cancellationToken);

            // Saved: let go of them, so the next batch's save does not have to look through every row of the push.
            foreach (CampaignRecipient row in rows)
            {
                _db.Entry(row).State = EntityState.Detached;
            }
        }

        private static DialerUploadResponse Map(DialerUpload u) => new()
        {
            UploadId = u.UploadId,
            DialerCampaignName = u.DialerCampaignName,
            TransactionId = u.TransactionId,
            Status = u.Status,
            TotalRows = u.TotalRows,
            NumbersProcessed = u.NumbersProcessed,
            NumbersNotProcessed = u.NumbersNotProcessed,
            FailedFilePath = u.FailedFilePath,
            ErrorMessage = u.ErrorMessage,
            CreatedDate = u.CreatedDate,
            CompletedDate = u.CompletedDate,
        };

        private static string? Truncate(string? value, int max) =>
            string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];
    }
}
