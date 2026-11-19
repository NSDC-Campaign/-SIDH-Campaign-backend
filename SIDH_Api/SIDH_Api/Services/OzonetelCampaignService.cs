using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Dialer;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Bridges a SIDH campaign to the client's Ozonetel outbound campaign: resolves
    /// candidates from SIDH, mints each one's personalized form URLs, and uploads
    /// phone + URLs in throttled batches. Ozonetel then runs the communication and
    /// its agents open the agent URL during calls.
    ///
    /// Candidate PII never lands in our database: the phone number and name are used
    /// in memory to build the upload row, and only the opaque ReferenceId/token are
    /// persisted.
    /// </summary>
    public class OzonetelCampaignService : IOzonetelCampaignService
    {
        /// <summary>The most candidates one push call can be set to send (Dialer:PushChunkSize, default 1000).</summary>
        public const int MaxPushChunkSize = 5000;

        private readonly int _chunkSize;
        private const string StatusQueued = "Queued";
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
        private readonly ILogger<OzonetelCampaignService> _logger;

        public OzonetelCampaignService(
            SidhContext db,
            ICampaignAudienceService audience,
            ICampaignRecipientService recipients,
            IFormLinkProtector links,
            IDialerClient dialer,
            IOptions<AppSettings> app,
            IAuditService audit,
            IOptions<CampaignRulesSettings> rules,
            IOptions<DialerSettings> dialerSettings,
            ILogger<OzonetelCampaignService> logger)
        {
            _db = db;
            _audience = audience;
            _recipients = recipients;
            _links = links;
            _dialer = dialer;
            _app = app.Value;
            _audit = audit;
            _rules = rules.Value;
            _chunkSize = Math.Clamp(dialerSettings.Value.PushChunkSize, 100, MaxPushChunkSize);
            _logger = logger;
        }

        public async Task<ServiceResult<OzonetelPushResult>> PushAsync(
            int campaignId, OzonetelPushRequest request, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<OzonetelPushResult>.Fail(
                    $"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            // A WhatsApp campaign is sent by this app through Ozonetel's WhatsApp
            // API (one send per candidate via /execute); it never goes through the
            // CloudAgent bulk upload, so a push here would only fail at Ozonetel.
            if (string.Equals(campaign.Channel, CampaignChannel.WhatsApp, StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<OzonetelPushResult>.Fail(
                    "WhatsApp campaigns are sent directly through the WhatsApp API, not pushed to the dialer. Use Execute (Send WhatsApp) instead.",
                    StatusCodes.Status400BadRequest);
            }

            if (campaign.FormId is null)
            {
                return ServiceResult<OzonetelPushResult>.Fail(
                    "This campaign has no form attached, so a form link cannot be generated. Attach a form first (Edit campaign).",
                    StatusCodes.Status400BadRequest);
            }

            if (string.IsNullOrWhiteSpace(campaign.OzonetelCampaignName))
            {
                return ServiceResult<OzonetelPushResult>.Fail(
                    $"This campaign has no dialer campaign set. Enter {_dialer.CampaignReferenceHelp} (Edit campaign).",
                    StatusCodes.Status400BadRequest);
            }

            if (!_dialer.IsConfigured)
            {
                // A server setting is missing, not a fault in the request: 503, with what to ask for.
                return ServiceResult<OzonetelPushResult>.Fail(
                    $"The dialer is not set up on the server ({_dialer.ProviderName} API token missing). Ask an administrator to set it.",
                    StatusCodes.Status503ServiceUnavailable);
            }

            // Pushing hands candidates to a dialler that will contact them, so a
            // stopped or completed campaign must be refused here exactly as the
            // direct send paths are (security assessment finding 14).
            if (!CampaignStatus.CanSend(campaign.Status))
            {
                _logger.LogWarning(
                    "Ozonetel push refused: campaign {CampaignId} is {Status}.", campaignId, campaign.Status);
                return ServiceResult<OzonetelPushResult>.Fail(
                    CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            // Why this campaign may contact people (lawful basis) and the rule that promotion needs consent.
            if (CampaignBasis.RunBlockedReason(campaign.LawfulBasis, campaign.MessageClass, _rules.RequireLawfulBasis) is { } blocked)
            {
                _logger.LogWarning("Ozonetel push refused: campaign {CampaignId}: {Reason}", campaignId, blocked);
                return ServiceResult<OzonetelPushResult>.Fail(blocked, StatusCodes.Status409Conflict);
            }

            // Nothing ticked pushes nobody: the operator either ticks candidates or chooses "Select all" in the picker.
            // (An empty selection used to mean everyone, which one careless click could turn into lakhs of calls.)
            if (!request.SelectAll && (request.ReferenceIds is null || request.ReferenceIds.All(string.IsNullOrWhiteSpace)))
            {
                return ServiceResult<OzonetelPushResult>.Fail(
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
                _logger.LogError(ex, "SIDH candidate fetch failed while pushing campaign {CampaignId} to Ozonetel.", campaignId);
                return ServiceResult<OzonetelPushResult>.Fail(
                    "Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            List<SidhCandidate> targets = audience.Targets;
            if (targets.Count == 0)
            {
                return ServiceResult<OzonetelPushResult>.Fail(
                    audience.EmptyReason("push", "pushed to the dialer"), StatusCodes.Status400BadRequest);
            }

            // "Select all": one chunk per call. Candidates with a number go first, so people SIDH has no number for can
            // never fill a chunk and stall the rest; the page calls again until nothing remains. Those already pushed
            // drop out of the audience by themselves (held back as "already pushed"), so each call takes the next chunk.
            int remaining = 0;
            int noPhoneInAudience = 0;
            if (request.SelectAll)
            {
                List<SidhCandidate> reachable = targets.Where(c => !string.IsNullOrWhiteSpace(c.MobileNumber)).ToList();
                noPhoneInAudience = targets.Count - reachable.Count;
                targets = reachable.Take(_chunkSize).ToList();
                remaining = reachable.Count - targets.Count;
            }

            // --- Build one upload row per reachable candidate.
            var result = new OzonetelPushResult
            {
                CampaignId = campaignId,
                OzonetelCampaignName = campaign.OzonetelCampaignName,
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
            await _recipients.EnsureRecipientsAsync(
                campaignId,
                targets.Where(c => !string.IsNullOrWhiteSpace(c.MobileNumber)).Select(c => c.ReferenceId).ToList(),
                userId,
                cancellationToken);

            var leads = new List<DialerLead>(targets.Count);
            foreach (SidhCandidate candidate in targets)
            {
                if (string.IsNullOrWhiteSpace(candidate.MobileNumber))
                {
                    // Nothing for Ozonetel to dial or message.
                    result.SkippedNoPhone++;
                    continue;
                }

                // The campaign's channel is sealed into the link, so a submission
                // reports the channel it was actually delivered on even if the
                // campaign is edited afterwards.
                // Two independent codes, not one code plus a "?src=agent" suffix.
                // Ozonetel accepts alphanumeric characters only in the value it
                // substitutes, which rules out a query string — and sealing the
                // agent marker inside the encrypted payload also stops a candidate
                // appending it to their own link to have the submission recorded as
                // agent-assisted.
                //
                // No leading slash: the value must be purely alphanumeric, so
                // Ozonetel's configured prefix has to end with "/form/".
                string candidateUrl = _links.Protect(
                    campaignId, candidate.ReferenceId, campaign.Channel, isAgent: false);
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
                //leads.Add(new OzonetelLead
                //{
                //    ReferenceId = candidate.ReferenceId,
                //    PhoneNumber = candidate.MobileNumber,
                //    Name = candidate.FullName,
                //    CandidateUrl = candidateUrl,
                //    // Ozonetel picks the column that suits the campaign they run:
                //    // agent calling uses AgentUrl, SMS/WhatsApp uses CandidateUrl.
                //    AgentUrl = agentUrl,
                //});
            }

            if (leads.Count == 0)
            {
                return ServiceResult<OzonetelPushResult>.Fail(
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
                    ProviderCampaign = campaign.OzonetelCampaignName,
                    Leads = batch,
                    FormLinkBase = string.IsNullOrWhiteSpace(_app.PublicBaseUrl) ? null : _app.PublicBaseUrl.TrimEnd('/') + "/form/",
                }, cancellationToken);
                providerNote = upload.Note ?? providerNote;

                var record = new OzonetelUpload
                {
                    CampaignId = campaignId,
                    OzonetelCampaignName = campaign.OzonetelCampaignName,
                    TransactionId = upload.TransactionId,
                    // A dialer that reports back later (Ozonetel's callback) starts as Queued; one that answers at once is Completed.
                    Status = upload.Success ? (upload.CompletesLater ? StatusQueued : StatusCompleted) : StatusFailed,
                    TotalRows = batch.Count,
                    ErrorMessage = upload.Success ? null : Truncate(upload.ErrorMessage, 1000),
                    CreatedDate = DateTime.UtcNow,
                    CompletedDate = upload.Success && upload.CompletesLater ? null : DateTime.UtcNow,
                    NumbersProcessed = upload.Success && !upload.CompletesLater ? batch.Count : null,
                    CreatedBy = userId > 0 ? userId : null,
                };

                _db.OzonetelUploads.Add(record);
                await _db.SaveChangesAsync(cancellationToken);

                if (upload.Success)
                {
                    result.QueuedRows += batch.Count;

                    // Mark the batch as handed over. This is the only record that
                    // Ozonetel actually accepted a candidate — the recipient row
                    // itself was written earlier, before anything left — so a failed
                    // batch stays unstamped and can be pushed again freely.
                    await MarkBatchQueuedAsync(campaignId, batch, cancellationToken);
                }
                else
                {
                    result.FailedRows += batch.Count;
                }

                result.Uploads.Add(Map(record));
            }

            await _audit.LogAsync(userId, "PushCampaignToOzonetel", nameof(Campaign), campaignId.ToString(), cancellationToken);
            _logger.LogInformation(
                "Pushed campaign {CampaignId} to {Dialer} campaign {DialerCampaign}: {Queued} queued, {Failed} failed, {Skipped} skipped (no phone).",
                campaignId, _dialer.ProviderName, campaign.OzonetelCampaignName, result.QueuedRows, result.FailedRows, result.SkippedNoPhone);

            result.ProviderNote = providerNote;

            string message = result.FailedRows == 0
                ? $"Queued {result.QueuedRows} candidate(s) with {_dialer.ProviderName}."
                : $"Queued {result.QueuedRows}, failed {result.FailedRows} of {leads.Count} row(s).";

            return ServiceResult<OzonetelPushResult>.Ok(result, message);
        }

        public Task<ServiceResult<CampaignPushPreview>> GetPushPreviewAsync(
            int campaignId, OzonetelPushRequest request, CancellationToken cancellationToken = default)
        {
            // The review step is channel-neutral; kept here so the existing
            // push-preview route keeps working for older clients.
            return _audience.GetPreviewAsync(campaignId, request, cancellationToken);
        }

        public async Task<ServiceResult<IReadOnlyList<OzonetelUploadResponse>>> GetUploadsAsync(
            int campaignId, CancellationToken cancellationToken = default)
        {
            List<OzonetelUpload> uploads = await _db.OzonetelUploads.AsNoTracking()
                .Where(u => u.CampaignId == campaignId)
                .OrderByDescending(u => u.CreatedDate)
                .Take(50)
                .ToListAsync(cancellationToken);

            IReadOnlyList<OzonetelUploadResponse> items = uploads.Select(Map).ToList();
            return ServiceResult<IReadOnlyList<OzonetelUploadResponse>>.Ok(items);
        }

        public async Task<int> ApplyUploadCallbackAsync(
            OzonetelUploadCallback callback, CancellationToken cancellationToken = default)
        {
            OzonetelUpload? upload = await _db.OzonetelUploads
                .FirstOrDefaultAsync(u => u.TransactionId == callback.TransactionId, cancellationToken);

            if (upload is null)
            {
                _logger.LogWarning(
                    "Ozonetel upload callback for unknown transaction {TransactionId}.", callback.TransactionId);
                return 0;
            }

            upload.NumbersProcessed = callback.NumbersProcessed;
            upload.NumbersNotProcessed = callback.NumbersNotProcessed;
            upload.FailedFilePath = Truncate(callback.FailedFilePath, 1000);
            upload.CompletedDate = DateTime.UtcNow;
            upload.Status = string.Equals(callback.Status, "failure", StringComparison.OrdinalIgnoreCase)
                ? StatusFailed
                : StatusCompleted;

            if (upload.Status == StatusFailed)
            {
                upload.ErrorMessage = Truncate(callback.Message, 1000);
            }

            await _db.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Ozonetel upload {TransactionId} completed: {Processed} processed, {NotProcessed} not processed.",
                callback.TransactionId, callback.NumbersProcessed, callback.NumbersNotProcessed);

            return 1;
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>
        /// Records that Ozonetel took these candidates: DeliveryStatus becomes Queued,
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
                // Ozonetel has accepted the batch, so a rejected push leaves no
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

        private static OzonetelUploadResponse Map(OzonetelUpload u) => new()
        {
            UploadId = u.UploadId,
            OzonetelCampaignName = u.OzonetelCampaignName,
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
