using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.Sms;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Services
{
    /// <summary>
    /// SMS orchestration: send via a resolved provider, persist a campaign-scoped
    /// log, expose paged/filtered logs, refresh + report on delivery, and retry
    /// failures — writing an audit trail throughout. Returns DTOs only.
    /// </summary>
    public class SmsService : ISmsService
    {
        /// <summary>
        /// Status of a send the gateway refused for a reason every following message would hit too (key, credit,
        /// template). Bulk sends and campaign runs stop when they see it; see SmsProviderResult.StopSending.
        /// </summary>
        public const int ProviderHaltedStatus = StatusCodes.Status503ServiceUnavailable;

        private readonly SidhContext _db;
        private readonly ISmsProviderResolver _providerResolver;
        private readonly ICampaignRecipientService _recipients;
        private readonly ISidhCandidateService _sidh;
        private readonly IAuditService _audit;
        private readonly ISuppressionService _suppressions;
        private readonly INumberFlagService _flags;
        private readonly ITemplateRenderer _renderer;
        private readonly IStateService _states;
        private readonly AppSettings _app;
        private readonly ILogger<SmsService> _logger;

        public SmsService(
            SidhContext db,
            ISmsProviderResolver providerResolver,
            ICampaignRecipientService recipients,
            ISidhCandidateService sidh,
            IAuditService audit,
            ISuppressionService suppressions,
            INumberFlagService flags,
            ITemplateRenderer renderer,
            IStateService states,
            IOptions<AppSettings> app,
            ILogger<SmsService> logger)
        {
            _db = db;
            _providerResolver = providerResolver;
            _recipients = recipients;
            _sidh = sidh;
            _audit = audit;
            _suppressions = suppressions;
            _flags = flags;
            _renderer = renderer;
            _states = states;
            _app = app.Value;
            _logger = logger;
        }

        public async Task<ServiceResult<SmsLogResponse>> SendAsync(
            SendSmsRequest request, int userId, CancellationToken cancellationToken = default)
        {
            // --- Campaign integration: every SMS is tied to an existing campaign.
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == request.CampaignId, cancellationToken);

            if (campaign is null)
            {
                return ServiceResult<SmsLogResponse>.Fail(
                    $"Campaign {request.CampaignId} was not found.", StatusCodes.Status404NotFound);
            }

            // Existing is not the same as active. Checked on every request so a
            // captured send cannot be replayed after the campaign is stopped
            // (security assessment finding 14).
            if (!CampaignStatus.CanSend(campaign.Status))
            {
                _logger.LogWarning(
                    "SMS send refused: campaign {CampaignId} is {Status}.", campaign.CampaignId, campaign.Status);
                return ServiceResult<SmsLogResponse>.Fail(
                    CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            // Do-not-contact list: checked on every send, whoever asks for it.
            if (await _suppressions.IsSuppressedAsync(request.ReferenceId, SuppressionChannel.Sms, cancellationToken))
            {
                return ServiceResult<SmsLogResponse>.Fail("This person has asked not to be contacted by SMS.", StatusCodes.Status409Conflict);
            }

            // Wrong-number flag: the SMS would reach someone else.
            if (await _flags.IsFlaggedAsync(request.ReferenceId, SuppressionChannel.Sms, cancellationToken))
            {
                return ServiceResult<SmsLogResponse>.Fail(NumberFlagMessages.Blocked, StatusCodes.Status409Conflict);
            }

            // --- Recipient lifecycle: create (or reuse) the recipient with a secure
            // token BEFORE sending; the message log reuses its reference + token.
            RecipientHandle recipient = await _recipients.EnsureRecipientAsync(
                campaign.CampaignId, request.ReferenceId, userId, cancellationToken: cancellationToken);

            // --- Resolve the candidate's number from SIDH in real time. The number is
            // used only in-memory to address this message and is never persisted.
            (bool resolvedOk, SidhCandidate? candidate, ServiceResult<SmsLogResponse>? failure) =
                await ResolveMobileAsync(campaign.CampaignId, recipient.ReferenceId, cancellationToken);
            if (!resolvedOk)
            {
                return failure!;
            }

            var log = new Smslog
            {
                CampaignId = campaign.CampaignId,
                ReferenceId = recipient.ReferenceId,
                Token = recipient.Token,
                DeliveryStatus = SmsStatus.Pending,
            };

            // --- Provider abstraction: resolve the active (or requested) gateway.
            ResolvedSmsProvider resolved = await _providerResolver.ResolveAsync(request.ProviderId, cancellationToken);

            // Dynamic templates: send through the campaign template's own registered
            // MSG91 flow id when it has one (falls back to the provider's global flow).
            // Gateways that send templates by name (Tata Tele) need the template name and the values in order.
            ComposedTemplate? composed = await ComposeTemplateAsync(
                campaign.CampaignId, campaign.SmsTemplateId, recipient.CampaignRecipientId, recipient.Token, candidate!, cancellationToken);
            string? providerTemplateId = await ResolveProviderTemplateIdAsync(composed?.TemplateId ?? campaign.SmsTemplateId, cancellationToken);

            bool halted = false;
            bool maySent = false;
            try
            {
                SmsProviderResult result = await resolved.Provider.SendAsync(
                    new SmsProviderMessage
                    {
                        MobileNumber = candidate!.MobileNumber!,
                        Message = request.Message,
                        ReferenceId = recipient.ReferenceId,
                        Token = recipient.Token,
                        TemplateId = providerTemplateId,
                        ProviderTemplateName = composed?.ProviderTemplateName,
                        TemplateValues = composed?.Values,
                        TemplateText = composed?.Content,
                        DltTemplateId = composed?.DltTemplateId,
                        Language = composed?.Language,
                    },
                    resolved.Configuration,
                    cancellationToken);

                halted = !result.Success && result.StopSending;

                log.MessageId = result.ProviderMessageId;
                // No clear answer: it may have been sent, so it is not marked failed (a retry could send it twice) and the
                // person counts as already sent to.
                maySent = result.MayHaveBeenSent;
                log.DeliveryStatus = result.Success || maySent ? result.Status : SmsStatus.Failed;
                log.SentDate = result.Success || maySent ? DateTime.UtcNow : null;
                log.ErrorMessage = result.Success ? null : result.ErrorMessage;
            }
            catch (Exception ex)
            {
                // --- Error handling: never surface a raw provider exception.
                _logger.LogError(ex, "SMS provider send failed for campaign {CampaignId} ref {ReferenceId}.",
                    request.CampaignId, recipient.ReferenceId);
                log.DeliveryStatus = SmsStatus.Failed;
                log.ErrorMessage = "SMS provider error. The message was recorded and can be retried.";
            }

            _db.Smslogs.Add(log);
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "SendSms", nameof(Smslog), log.SmslogId.ToString(), cancellationToken);

            // --- Update delivery status on the recipient after the send.
            await _recipients.UpdateDeliveryAsync(
                campaign.CampaignId, recipient.ReferenceId, log.DeliveryStatus, log.SentDate, null, cancellationToken);

            if (halted)
            {
                return ServiceResult<SmsLogResponse>.Fail(log.ErrorMessage ?? "The SMS gateway refused to send.", ProviderHaltedStatus);
            }

            SmsLogResponse dto = Map(log, campaign.CampaignName);
            return SmsStatus.IsFailed(log.DeliveryStatus)
                ? ServiceResult<SmsLogResponse>.Ok(dto, "SMS could not be sent and was logged as failed.")
                : maySent ? ServiceResult<SmsLogResponse>.Ok(dto, log.ErrorMessage ?? "It is not known whether the SMS was sent.")
                : ServiceResult<SmsLogResponse>.Ok(dto, "SMS submitted successfully.");
        }

        /// <summary>Why an SMS send with no candidates chosen is refused.</summary>
        public const string NoSelectionMessage =
            "Choose the candidates to send to. To send to the campaign's whole audience, use Send SMS on the campaign page: "
            + "it applies the campaign's target states and languages and sends in the background.";

        /// <summary>Why a send of many one by one is refused when the gateway takes files: each would be its own Tata Tele campaign.</summary>
        public const string UseCampaignPageMessage =
            "To send to many candidates, use Send SMS on the campaign page: it puts them in one file for Tata Tele.";

        public async Task<ServiceResult<SmsBulkSendResult>> SendBulkAsync(
            SendBulkSmsRequest request, int userId, CancellationToken cancellationToken = default)
        {
            const int maxCandidates = 1000;

            Campaign? bulkCampaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == request.CampaignId, cancellationToken);
            if (bulkCampaign is null)
            {
                return ServiceResult<SmsBulkSendResult>.Fail(
                    $"Campaign {request.CampaignId} was not found.", StatusCodes.Status404NotFound);
            }

            // A bulk send is the highest-volume way to abuse a closed campaign, so
            // the status check matters most here (security assessment finding 14).
            if (!CampaignStatus.CanSend(bulkCampaign.Status))
            {
                _logger.LogWarning(
                    "Bulk SMS refused: campaign {CampaignId} is {Status}.", bulkCampaign.CampaignId, bulkCampaign.Status);
                return ServiceResult<SmsBulkSendResult>.Fail(
                    CampaignStatus.SendBlockedMessage(bulkCampaign.Status), StatusCodes.Status409Conflict);
            }

            // Only the operator's own selection. "Nobody chosen" used to mean the first 1,000 candidates of the whole
            // country, before the campaign's target states and languages were applied; sending to a campaign's whole
            // audience goes through the campaign page's Send SMS (a background run that applies the targeting).
            if (request.ReferenceIds is not { Count: > 0 })
            {
                return ServiceResult<SmsBulkSendResult>.Fail(NoSelectionMessage, StatusCodes.Status400BadRequest);
            }

            if ((await _providerResolver.ResolveAsync(request.ProviderId, cancellationToken)).Provider is IBulkSmsProvider)
            {
                return ServiceResult<SmsBulkSendResult>.Fail(UseCampaignPageMessage, StatusCodes.Status400BadRequest);
            }

            List<string> targetRefs = request.ReferenceIds
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            // Do-not-contact list: people who asked not to be sent SMS are dropped before anything is sent.
            HashSet<string> optedOut = await _suppressions.GetSuppressedAsync(SuppressionChannel.Sms, cancellationToken);
            int skippedOptedOut = targetRefs.Count(r => optedOut.Contains(r));
            if (skippedOptedOut > 0)
            {
                _logger.LogInformation("Bulk SMS on campaign {CampaignId}: {Count} candidate(s) skipped (do-not-contact list).",
                    request.CampaignId, skippedOptedOut);
                targetRefs = targetRefs.Where(r => !optedOut.Contains(r)).ToList();
            }

            // Wrong-number flags: those SMS would reach someone else.
            var wrongNumbers = await _flags.GetFlaggedAsync(SuppressionChannel.Sms, cancellationToken);
            int skippedWrongNumber = targetRefs.Count(r => wrongNumbers.ContainsKey(r));
            if (skippedWrongNumber > 0)
            {
                _logger.LogInformation("Bulk SMS on campaign {CampaignId}: {Count} candidate(s) skipped (number flagged as wrong).",
                    request.CampaignId, skippedWrongNumber);
                targetRefs = targetRefs.Where(r => !wrongNumbers.ContainsKey(r)).ToList();
            }

            if (targetRefs.Count == 0)
            {
                return ServiceResult<SmsBulkSendResult>.Fail(
                    skippedOptedOut + skippedWrongNumber > 0
                        ? "Everyone selected has asked not to be contacted by SMS or has a number flagged as wrong, so nothing was sent."
                        : "No candidates were selected.",
                    StatusCodes.Status400BadRequest);
            }

            if (targetRefs.Count > maxCandidates)
            {
                _logger.LogWarning("Bulk SMS on campaign {CampaignId}: capping at {Max} of {Total} candidates.",
                    request.CampaignId, maxCandidates, targetRefs.Count);
                targetRefs = targetRefs.Take(maxCandidates).ToList();
            }

            var result = new SmsBulkSendResult { TotalCandidates = targetRefs.Count };
            foreach (string referenceId in targetRefs)
            {
                ServiceResult<SmsLogResponse> send = await SendAsync(
                    new SendSmsRequest
                    {
                        CampaignId = request.CampaignId,
                        ReferenceId = referenceId,
                        Message = request.Message,
                        ProviderId = request.ProviderId,
                    },
                    userId, cancellationToken);

                // Every following message would be refused the same way (key, credit, template): stop here.
                if (send.StatusCode == ProviderHaltedStatus)
                {
                    result.Failed++;
                    result.StoppedReason = send.Message;
                    _logger.LogError("Bulk SMS on campaign {CampaignId} stopped after {Done} of {Total}: {Reason}",
                        request.CampaignId, result.Sent + result.Failed, result.TotalCandidates, send.Message);
                    break;
                }

                bool ok = send.Success && send.Data is not null && !SmsStatus.IsFailed(send.Data.DeliveryStatus);
                if (ok)
                {
                    result.Sent++;
                }
                else
                {
                    result.Failed++;
                }
            }

            await _audit.LogAsync(userId, "SendBulkSms", nameof(Entities.Campaign), request.CampaignId.ToString(), cancellationToken);
            return ServiceResult<SmsBulkSendResult>.Ok(result,
                $"Sent {result.Sent}, failed {result.Failed} of {result.TotalCandidates} candidate(s)."
                + (result.StoppedReason is null ? string.Empty : $" Sending stopped early: {result.StoppedReason}"));
        }

        public async Task<ServiceResult<PagedResult<SmsLogResponse>>> GetLogsAsync(
            SmsLogQueryParameters parameters, CancellationToken cancellationToken = default)
        {
            IQueryable<Smslog> query = _db.Smslogs.AsNoTracking();

            if (parameters.CampaignId is int campaignId)
            {
                query = query.Where(s => s.CampaignId == campaignId);
            }

            if (!string.IsNullOrWhiteSpace(parameters.Status))
            {
                string status = parameters.Status.Trim();
                query = query.Where(s => s.DeliveryStatus == status);
            }

            if (parameters.FromDate is DateTime fromDate)
            {
                query = query.Where(s => s.SentDate >= fromDate);
            }

            if (parameters.ToDate is DateTime toDate)
            {
                query = query.Where(s => s.SentDate <= toDate);
            }

            if (!string.IsNullOrWhiteSpace(parameters.Search))
            {
                string term = parameters.Search.Trim();
                query = query.Where(s =>
                    s.ReferenceId.Contains(term)
                    || (s.MessageId != null && s.MessageId.Contains(term)));
            }

            int totalCount = await query.CountAsync(cancellationToken);

            query = ApplySort(query, parameters);

            List<SmsLogResponse> items = await query
                .Skip((parameters.Page - 1) * parameters.PageSize)
                .Take(parameters.PageSize)
                .Select(s => new SmsLogResponse
                {
                    SmsLogId = s.SmslogId,
                    CampaignId = s.CampaignId,
                    CampaignName = s.Campaign.CampaignName,
                    ReferenceId = s.ReferenceId,
                    MessageId = s.MessageId,
                    DeliveryStatus = s.DeliveryStatus,
                    SentDate = s.SentDate,
                    DeliveredDate = s.DeliveredDate,
                    ErrorMessage = s.ErrorMessage,
                })
                .ToListAsync(cancellationToken);

            var paged = new PagedResult<SmsLogResponse>(items, parameters.Page, parameters.PageSize, totalCount);
            return ServiceResult<PagedResult<SmsLogResponse>>.Ok(paged);
        }

        public async Task<ServiceResult<SmsStatusResponse>> GetStatusAsync(
            long smsLogId, CancellationToken cancellationToken = default)
        {
            Smslog? log = await _db.Smslogs.FirstOrDefaultAsync(s => s.SmslogId == smsLogId, cancellationToken);
            if (log is null)
            {
                return ServiceResult<SmsStatusResponse>.Fail("SMS log not found.", StatusCodes.Status404NotFound);
            }

            // Pull the freshest status from the provider while the message is in flight.
            if (!string.IsNullOrWhiteSpace(log.MessageId) && SmsStatus.IsPending(log.DeliveryStatus))
            {
                try
                {
                    ResolvedSmsProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);
                    SmsProviderStatusResult status = await resolved.Provider.GetStatusAsync(
                        log.MessageId, resolved.Configuration, cancellationToken);

                    if (!string.IsNullOrWhiteSpace(status.Status)
                        && !string.Equals(status.Status, log.DeliveryStatus, StringComparison.OrdinalIgnoreCase))
                    {
                        log.DeliveryStatus = status.Status;
                        log.DeliveredDate = status.DeliveredDate ?? log.DeliveredDate;
                        log.ErrorMessage = status.ErrorMessage ?? log.ErrorMessage;
                        await _db.SaveChangesAsync(cancellationToken);

                        // Propagate the confirmed delivery to the recipient record.
                        await _recipients.UpdateDeliveryAsync(
                            log.CampaignId, log.ReferenceId, log.DeliveryStatus, log.SentDate, log.DeliveredDate, cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not refresh provider status for SMS {SmsLogId}.", smsLogId);
                }
            }

            return ServiceResult<SmsStatusResponse>.Ok(new SmsStatusResponse
            {
                SmsLogId = log.SmslogId,
                DeliveryStatus = log.DeliveryStatus,
                MessageId = log.MessageId,
                SentDate = log.SentDate,
                DeliveredDate = log.DeliveredDate,
                ErrorMessage = log.ErrorMessage,
            });
        }

        public async Task<ServiceResult<SmsLogResponse>> RetryAsync(
            long smsLogId, int userId, CancellationToken cancellationToken = default)
        {
            Smslog? log = await _db.Smslogs
                .Include(s => s.Campaign)
                .FirstOrDefaultAsync(s => s.SmslogId == smsLogId, cancellationToken);

            if (log is null)
            {
                return ServiceResult<SmsLogResponse>.Fail("SMS log not found.", StatusCodes.Status404NotFound);
            }

            if (!SmsStatus.IsRetryable(log.DeliveryStatus))
            {
                return ServiceResult<SmsLogResponse>.Fail(
                    "Only failed SMS messages can be retried.", StatusCodes.Status409Conflict);
            }

            // Retry is a send too: a stopped campaign must not reach a candidate
            // through the retry path any more than through the send path.
            if (!CampaignStatus.CanSend(log.Campaign?.Status))
            {
                _logger.LogWarning(
                    "SMS retry refused: campaign {CampaignId} is {Status}.", log.CampaignId, log.Campaign?.Status);
                return ServiceResult<SmsLogResponse>.Fail(
                    CampaignStatus.SendBlockedMessage(log.Campaign?.Status), StatusCodes.Status409Conflict);
            }

            // A retry is a send too: a request not to be contacted made after the first attempt still applies.
            if (await _suppressions.IsSuppressedAsync(log.ReferenceId, SuppressionChannel.Sms, cancellationToken))
            {
                return ServiceResult<SmsLogResponse>.Fail("This person has asked not to be contacted by SMS.", StatusCodes.Status409Conflict);
            }

            if (await _flags.IsFlaggedAsync(log.ReferenceId, SuppressionChannel.Sms, cancellationToken))
            {
                return ServiceResult<SmsLogResponse>.Fail(NumberFlagMessages.Blocked, StatusCodes.Status409Conflict);
            }

            // Re-resolve the number from SIDH by ReferenceId (never stored locally).
            (bool resolvedOk, SidhCandidate? candidate, ServiceResult<SmsLogResponse>? failure) =
                await ResolveMobileAsync(log.CampaignId, log.ReferenceId, cancellationToken);
            if (!resolvedOk)
            {
                return failure!;
            }

            long? recipientId = await _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.CampaignId == log.CampaignId && r.ReferenceId == log.ReferenceId)
                .Select(r => (long?)r.CampaignRecipientId)
                .FirstOrDefaultAsync(cancellationToken);
            ComposedTemplate? composed = string.IsNullOrEmpty(log.Token)
                ? null
                : await ComposeTemplateAsync(log.CampaignId, log.Campaign?.SmsTemplateId, recipientId, log.Token, candidate!, cancellationToken);

            ResolvedSmsProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);
            string? providerTemplateId = await ResolveProviderTemplateIdAsync(composed?.TemplateId ?? log.Campaign?.SmsTemplateId, cancellationToken);

            try
            {
                // The message is composed again from the campaign template, with the same link token as the first send.
                SmsProviderResult result = await resolved.Provider.SendAsync(
                    new SmsProviderMessage
                    {
                        MobileNumber = candidate!.MobileNumber!,
                        Message = composed?.Text ?? "(resend)",
                        ReferenceId = log.ReferenceId,
                        Token = log.Token,
                        TemplateId = providerTemplateId,
                        ProviderTemplateName = composed?.ProviderTemplateName,
                        TemplateValues = composed?.Values,
                        TemplateText = composed?.Content,
                        DltTemplateId = composed?.DltTemplateId,
                        Language = composed?.Language,
                    },
                    resolved.Configuration,
                    cancellationToken);

                log.MessageId = result.ProviderMessageId ?? log.MessageId;
                log.DeliveryStatus = result.Success || result.MayHaveBeenSent ? result.Status : SmsStatus.Failed;
                log.SentDate = result.Success || result.MayHaveBeenSent ? DateTime.UtcNow : log.SentDate;
                log.DeliveredDate = null;
                log.ErrorMessage = result.Success ? null : result.ErrorMessage;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SMS retry failed for {SmsLogId}.", smsLogId);
                log.DeliveryStatus = SmsStatus.Failed;
                log.ErrorMessage = "SMS provider error during retry.";
                await _db.SaveChangesAsync(cancellationToken);
                await _audit.LogAsync(userId, "RetrySmsFailed", nameof(Smslog), smsLogId.ToString(), cancellationToken);
                return ServiceResult<SmsLogResponse>.Fail(
                    "SMS provider failed during retry.", StatusCodes.Status502BadGateway);
            }

            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "RetrySms", nameof(Smslog), smsLogId.ToString(), cancellationToken);

            return ServiceResult<SmsLogResponse>.Ok(Map(log, log.Campaign?.CampaignName),
                SmsStatus.IsFailed(log.DeliveryStatus) ? $"The SMS could not be sent. {log.ErrorMessage}"
                : log.ErrorMessage ?? "SMS retry submitted.");
        }

        public async Task<ServiceResult<SmsDeliveryReportResponse>> GetDeliveryReportAsync(
            int? campaignId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default)
        {
            IQueryable<Smslog> query = _db.Smslogs.AsNoTracking();

            if (campaignId is int cid)
            {
                query = query.Where(s => s.CampaignId == cid);
            }

            if (fromDate is DateTime from)
            {
                query = query.Where(s => s.SentDate >= from);
            }

            if (toDate is DateTime to)
            {
                query = query.Where(s => s.SentDate <= to);
            }

            List<SmsStatusCount> byStatus = await query
                .GroupBy(s => s.DeliveryStatus ?? "Unknown")
                .Select(g => new SmsStatusCount { Status = g.Key, Count = (long)g.Count() })
                .ToListAsync(cancellationToken);

            long total = byStatus.Sum(x => x.Count);
            long delivered = byStatus.Where(x => SmsStatus.IsDelivered(x.Status)).Sum(x => x.Count);
            long failed = byStatus.Where(x => SmsStatus.IsFailed(x.Status)).Sum(x => x.Count);
            long pending = Math.Max(0, total - delivered - failed);

            var report = new SmsDeliveryReportResponse
            {
                TotalSent = total,
                Delivered = delivered,
                Pending = pending,
                Failed = failed,
                DeliveryRate = Percent(delivered, total),
                FailureRate = Percent(failed, total),
                ByStatus = byStatus.OrderByDescending(x => x.Count).ToList(),
            };

            return ServiceResult<SmsDeliveryReportResponse>.Ok(report);
        }

        public async Task<int> ApplyDeliveryReportsAsync(
            IReadOnlyList<DeliveryReportUpdate> updates, CancellationToken cancellationToken = default)
        {
            if (updates.Count == 0)
            {
                return 0;
            }

            int applied = 0;
            foreach (DeliveryReportUpdate update in updates)
            {
                Smslog? log = await _db.Smslogs
                    .FirstOrDefaultAsync(s => s.MessageId == update.ProviderMessageId, cancellationToken);

                if (log is null)
                {
                    _logger.LogWarning("SMS delivery report for unknown message id {MessageId}.", update.ProviderMessageId);
                    continue;
                }

                // Don't regress a message that already reached a terminal state.
                if (!SmsStatus.IsPending(log.DeliveryStatus)
                    || string.Equals(log.DeliveryStatus, update.Status, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                log.DeliveryStatus = update.Status;
                if (SmsStatus.IsDelivered(update.Status))
                {
                    log.DeliveredDate = update.DeliveredDate ?? DateTime.UtcNow;
                }

                if (!string.IsNullOrWhiteSpace(update.ErrorMessage))
                {
                    log.ErrorMessage = update.ErrorMessage;
                }

                await _db.SaveChangesAsync(cancellationToken);
                await _recipients.UpdateDeliveryAsync(
                    log.CampaignId, log.ReferenceId, log.DeliveryStatus, log.SentDate, log.DeliveredDate, cancellationToken);
                applied++;
            }

            return applied;
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>
        /// The registered MSG91 template (flow) id for a campaign's SMS template, or
        /// null when the campaign has no template or it isn't registered yet — in
        /// which case the provider falls back to its globally configured flow.
        /// </summary>
        private async Task<string?> ResolveProviderTemplateIdAsync(int? smsTemplateId, CancellationToken cancellationToken)
        {
            if (smsTemplateId is not int templateId)
            {
                return null;
            }

            return await _db.SmsTemplateMasters.AsNoTracking()
                .Where(t => t.TemplateId == templateId)
                .Select(t => t.Msg91TemplateId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        /// <summary>
        /// Resolves the candidate's mobile number from SIDH by ReferenceId. On
        /// failure, marks the recipient as failed and returns a ready ServiceResult.
        /// </summary>
        private async Task<(bool ok, SidhCandidate? candidate, ServiceResult<SmsLogResponse>? failure)> ResolveMobileAsync(
            int campaignId, string referenceId, CancellationToken cancellationToken)
        {
            SidhCandidate? candidate;
            try
            {
                candidate = await _sidh.GetCandidateByReferenceIdAsync(referenceId, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH lookup failed for reference {ReferenceId}.", referenceId);
                await _recipients.UpdateDeliveryAsync(campaignId, referenceId, SmsStatus.Failed, null, null, cancellationToken);
                return (false, null, ServiceResult<SmsLogResponse>.Fail(
                    "Could not reach SIDH to resolve the candidate.", StatusCodes.Status502BadGateway));
            }

            if (candidate is null || string.IsNullOrWhiteSpace(candidate.MobileNumber))
            {
                await _recipients.UpdateDeliveryAsync(campaignId, referenceId, SmsStatus.Failed, null, null, cancellationToken);
                return (false, null, ServiceResult<SmsLogResponse>.Fail(
                    $"Candidate '{referenceId}' has no reachable number in SIDH.", StatusCodes.Status404NotFound));
            }

            return (true, candidate, null);
        }

        /// <summary>One SMS composed from a campaign template for one candidate.</summary>
        private sealed record ComposedTemplate(
            string Language, string Text, string? ProviderTemplateName, IReadOnlyList<string> Values, string Content, string? DltTemplateId,
            int TemplateId);

        /// <summary>
        /// Composes the SMS from the campaign's template in the recipient's language (English when that language has no
        /// active variant): the full text, the gateway's template name for that language, and the variable values in the
        /// order the variables appear in the text. Null when the campaign has no SMS template or no usable variant.
        ///
        /// A bulk send saves the language on the recipient before it gets here. A recipient with none saved yet (a single
        /// SMS sent from the screen) gets the same rule as a bulk send: preferred language, else their state's, else
        /// English. The language actually used is then saved, so the candidate's form opens in it too.
        ///
        /// A campaign with a template per language sends one of those (see SmsLanguage), with no fallback to English.
        /// </summary>
        private async Task<ComposedTemplate?> ComposeTemplateAsync(
            int campaignId, int? smsTemplateId, long? campaignRecipientId, string token, SidhCandidate candidate, CancellationToken cancellationToken)
        {
            if (smsTemplateId is not int templateId)
            {
                return null;
            }

            List<CampaignSmsText> chosen = await CampaignSmsText.LoadAsync(_db, campaignId, cancellationToken);
            bool ownTemplates = chosen.Count > 0;
            string? language = campaignRecipientId is long id
                ? await _db.CampaignRecipients.AsNoTracking()
                    .Where(r => r.CampaignRecipientId == id)
                    .Select(r => r.Language)
                    .FirstOrDefaultAsync(cancellationToken)
                : null;
            bool saveLanguage = false;
            if (ownTemplates && !chosen.Any(c => string.Equals(c.Language, language?.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                language = SmsLanguage.For(candidate, chosen.Select(c => c.Language).ToList(), await _states.GetStateLanguageMapAsync(cancellationToken));
                if (language is null)
                {
                    return null;
                }
            }
            else if (string.IsNullOrWhiteSpace(language))
            {
                IReadOnlyDictionary<string, string?> stateLanguages = await _states.GetStateLanguageMapAsync(cancellationToken);
                language = CandidateLanguage.Resolve(candidate, stateLanguages);
                saveLanguage = campaignRecipientId is not null;
            }

            language = language.Trim();

            List<SmsTemplateLanguage> variants = ownTemplates ? chosen.Select(c => c.Text).OfType<SmsTemplateLanguage>().ToList() : await _db.SmsTemplateLanguages.AsNoTracking()
                .Where(l => l.TemplateId == templateId && l.IsActive)
                .ToListAsync(cancellationToken);
            SmsTemplateLanguage? variant =
                variants.FirstOrDefault(v => string.Equals(v.Language, language, StringComparison.OrdinalIgnoreCase))
                ?? (ownTemplates ? null : variants.FirstOrDefault(v => string.Equals(v.Language, "en", StringComparison.OrdinalIgnoreCase)));
            if (variant is null)
            {
                return null;
            }

            if (ownTemplates && campaignRecipientId is not null)
            {
                await _db.CampaignRecipients
                    .Where(r => r.CampaignRecipientId == campaignRecipientId && (r.Language == null || r.Language != variant.Language))
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Language, variant.Language), cancellationToken);
            }
            else if (saveLanguage)
            {
                // Only while still unset, so a language a bulk send saved meanwhile is never overwritten.
                await _db.CampaignRecipients
                    .Where(r => r.CampaignRecipientId == campaignRecipientId && (r.Language == null || r.Language == ""))
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Language, variant.Language), cancellationToken);
            }

            Dictionary<string, string?> values = TemplateVariables.ForCandidate(candidate, _app.PublicBaseUrl, token, _app.ShortLinkBase);
            List<string> ordered = TemplateRenderer.VariablesInOrder(variant.TemplateContent)
                .Select(name => values.TryGetValue(name, out string? v) ? v ?? string.Empty : string.Empty)
                .ToList();

            return new ComposedTemplate(
                variant.Language, _renderer.Render(variant.TemplateContent, values), variant.ProviderTemplateName, ordered,
                variant.TemplateContent, variant.DltTemplateId, variant.TemplateId);
        }

        private static IQueryable<Smslog> ApplySort(IQueryable<Smslog> query, SmsLogQueryParameters p)
        {
            bool desc = p.SortDescending;
            return (p.SortBy?.Trim().ToLowerInvariant()) switch
            {
                "campaignid" => desc ? query.OrderByDescending(s => s.CampaignId) : query.OrderBy(s => s.CampaignId),
                "status" or "deliverystatus" => desc
                    ? query.OrderByDescending(s => s.DeliveryStatus)
                    : query.OrderBy(s => s.DeliveryStatus),
                "delivereddate" => desc ? query.OrderByDescending(s => s.DeliveredDate) : query.OrderBy(s => s.DeliveredDate),
                "smslogid" => desc ? query.OrderByDescending(s => s.SmslogId) : query.OrderBy(s => s.SmslogId),
                _ => desc ? query.OrderByDescending(s => s.SentDate) : query.OrderBy(s => s.SentDate),
            };
        }

        private static SmsLogResponse Map(Smslog log, string? campaignName) => new()
        {
            SmsLogId = log.SmslogId,
            CampaignId = log.CampaignId,
            CampaignName = campaignName,
            ReferenceId = log.ReferenceId,
            MessageId = log.MessageId,
            DeliveryStatus = log.DeliveryStatus,
            SentDate = log.SentDate,
            DeliveredDate = log.DeliveredDate,
            ErrorMessage = log.ErrorMessage,
        };

        private static double Percent(long part, long total) =>
            total == 0 ? 0 : Math.Round((double)part / total * 100, 1);
    }
}
