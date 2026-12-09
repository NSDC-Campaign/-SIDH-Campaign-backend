using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.WhatsApp;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.WhatsApp;

namespace SIDH_Api.Services
{
    /// <summary>
    /// WhatsApp Business orchestration: send approved-template messages via a
    /// resolved provider, persist campaign-scoped logs, expose status/delivery
    /// reporting and templates, and retry failures (single or bulk) — writing an
    /// audit trail throughout. Returns DTOs only.
    /// </summary>
    public class WhatsAppService : IWhatsAppService
    {
        private const int DefaultRetryBatch = 50;
        private const int MaxRetryBatch = 200;

        /// <summary>
        /// Status of a send the gateway refused for a reason every following message would hit too (token, account,
        /// template, rate limit). Campaign runs stop when they see it; see WhatsAppProviderResult.StopSending.
        /// </summary>
        public const int ProviderHaltedStatus = StatusCodes.Status503ServiceUnavailable;

        private readonly SidhContext _db;
        private readonly IWhatsAppProviderResolver _providerResolver;
        private readonly ICampaignRecipientService _recipients;
        private readonly ISidhCandidateService _sidh;
        private readonly IFormLinkProtector _links;
        private readonly IAuditService _audit;
        private readonly ISuppressionService _suppressions;
        private readonly INumberFlagService _flags;
        private readonly AppSettings _app;
        private readonly ILogger<WhatsAppService> _logger;

        public WhatsAppService(
            SidhContext db,
            IWhatsAppProviderResolver providerResolver,
            ICampaignRecipientService recipients,
            ISidhCandidateService sidh,
            IFormLinkProtector links,
            IAuditService audit,
            ISuppressionService suppressions,
            INumberFlagService flags,
            IOptions<AppSettings> app,
            ILogger<WhatsAppService> logger)
        {
            _db = db;
            _providerResolver = providerResolver;
            _recipients = recipients;
            _sidh = sidh;
            _links = links;
            _audit = audit;
            _suppressions = suppressions;
            _flags = flags;
            _app = app.Value;
            _logger = logger;
        }

        public async Task<ServiceResult<WhatsAppMessageResponse>> SendAsync(
            SendWhatsAppMessageRequest request, int userId, CancellationToken cancellationToken = default)
        {
            // --- Campaign integration: every message is tied to an existing campaign.
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == request.CampaignId, cancellationToken);

            if (campaign is null)
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail(
                    $"Campaign {request.CampaignId} was not found.", StatusCodes.Status404NotFound);
            }

            // Existing is not the same as active: a stopped or completed campaign
            // must not reach a candidate, checked server-side on every request so a
            // captured request cannot be replayed (security assessment finding 14).
            if (!CampaignStatus.CanSend(campaign.Status))
            {
                _logger.LogWarning(
                    "WhatsApp send refused: campaign {CampaignId} is {Status}.", campaign.CampaignId, campaign.Status);
                return ServiceResult<WhatsAppMessageResponse>.Fail(
                    CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            // Do-not-contact list: checked on every send, whoever asks for it.
            if (await _suppressions.IsSuppressedAsync(request.ReferenceId, SuppressionChannel.WhatsApp, cancellationToken))
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail("This person has asked not to be contacted on WhatsApp.", StatusCodes.Status409Conflict);
            }

            // Wrong-number flag: the message would reach someone else.
            if (await _flags.IsFlaggedAsync(request.ReferenceId, SuppressionChannel.WhatsApp, cancellationToken))
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail(NumberFlagMessages.Blocked, StatusCodes.Status409Conflict);
            }

            // --- Provider abstraction: resolve the active (or requested) gateway.
            ResolvedWhatsAppProvider resolved = await _providerResolver.ResolveAsync(request.ProviderId, cancellationToken);

            // --- Message templates: outbound messages must use an approved template.
            if (!await TemplateExistsAsync(resolved, request.TemplateName, cancellationToken))
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail(
                    $"'{request.TemplateName}' is not an approved WhatsApp template.", StatusCodes.Status400BadRequest);
            }

            // --- Recipient lifecycle: create (or reuse) the recipient with a secure
            // token BEFORE sending; the message log reuses its reference + token.
            RecipientHandle recipient = await _recipients.EnsureRecipientAsync(
                campaign.CampaignId, request.ReferenceId, userId,
                string.IsNullOrWhiteSpace(request.LanguageCode) ? null : request.LanguageCode.Trim(), cancellationToken);

            // --- Resolve the candidate's number from SIDH in real time (never stored).
            (SidhCandidate? candidate, bool sidhDown) =
                await TryResolveCandidateAsync(recipient.ReferenceId, cancellationToken);
            if (candidate is null)
            {
                await _recipients.UpdateDeliveryAsync(
                    campaign.CampaignId, recipient.ReferenceId, WhatsAppStatus.Failed, null, null, cancellationToken);
                return ServiceResult<WhatsAppMessageResponse>.Fail(
                    sidhDown
                        ? "Could not reach SIDH to resolve the candidate."
                        : $"Candidate '{recipient.ReferenceId}' has no reachable number in SIDH.",
                    sidhDown ? StatusCodes.Status502BadGateway : StatusCodes.Status404NotFound);
            }

            // --- Form link: the code the template's URL button carries. Minted once per
            // recipient and stored, so the candidate holds one stable link across retries.
            string? formLinkCode = await EnsureFormLinkCodeAsync(
                campaign.CampaignId, recipient.ReferenceId, campaign.Channel, cancellationToken);

            // The log row is saved first so its id can travel with the message as our tracking value: providers that
            // echo it on their status callbacks (Tata Tele) are matched to this row by it.
            var log = new WhatsAppLog
            {
                CampaignId = campaign.CampaignId,
                ReferenceId = recipient.ReferenceId,
                Token = recipient.Token,
                TemplateName = request.TemplateName,
                DeliveryStatus = WhatsAppStatus.Pending,
            };
            _db.WhatsAppLogs.Add(log);
            await _db.SaveChangesAsync(cancellationToken);

            bool halted = false;
            DateTime attempt = WhatsAppCallbackData.AttemptTime();
            try
            {
                WhatsAppProviderResult result = await resolved.Provider.SendAsync(
                    new WhatsAppProviderMessage
                    {
                        MobileNumber = candidate.MobileNumber!,
                        TemplateName = request.TemplateName,
                        LanguageCode = string.IsNullOrWhiteSpace(request.LanguageCode) ? "en" : request.LanguageCode.Trim(),
                        Parameters = request.Parameters ?? new List<string>(),
                        ReferenceId = recipient.ReferenceId,
                        Token = recipient.Token,
                        FormLinkCode = formLinkCode,
                        CallbackData = WhatsAppCallbackData.Format(log.WhatsAppLogId, attempt),
                        Variables = TemplateVariables.ForCandidate(candidate, PublicBaseUrl(), recipient.Token),
                    },
                    resolved.Configuration,
                    cancellationToken);

                halted = !result.Success && result.StopSending;
                log.MessageId = result.ProviderMessageId;
                log.DeliveryStatus = result.Success ? result.Status : WhatsAppStatus.Failed;
                log.SentDate = result.Success ? attempt : null;
                log.ErrorMessage = result.Success ? null : result.ErrorMessage;
            }
            catch (Exception ex)
            {
                // --- Error handling: never surface a raw provider exception.
                _logger.LogError(ex, "WhatsApp provider send failed for campaign {CampaignId} ref {ReferenceId}.",
                    request.CampaignId, recipient.ReferenceId);
                log.DeliveryStatus = WhatsAppStatus.Failed;
                log.ErrorMessage = "WhatsApp provider error. The message was recorded and can be retried.";
            }

            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "SendWhatsApp", nameof(WhatsAppLog), log.WhatsAppLogId.ToString(), cancellationToken);

            // --- Update delivery status on the recipient after the send.
            await _recipients.UpdateDeliveryAsync(
                campaign.CampaignId, recipient.ReferenceId, log.DeliveryStatus, log.SentDate, null, cancellationToken);

            if (halted)
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail(
                    log.ErrorMessage ?? "The WhatsApp gateway refused to send.", ProviderHaltedStatus);
            }

            WhatsAppMessageResponse dto = Map(log, campaign.CampaignName);
            return WhatsAppStatus.IsFailed(log.DeliveryStatus)
                ? ServiceResult<WhatsAppMessageResponse>.Ok(dto, "WhatsApp message could not be sent and was logged as failed.")
                : ServiceResult<WhatsAppMessageResponse>.Ok(dto, "WhatsApp message submitted successfully.");
        }

        public async Task<ServiceResult<WhatsAppStatusResponse>> GetStatusAsync(
            long whatsAppLogId, CancellationToken cancellationToken = default)
        {
            WhatsAppLog? log = await _db.WhatsAppLogs.FirstOrDefaultAsync(w => w.WhatsAppLogId == whatsAppLogId, cancellationToken);
            if (log is null)
            {
                return ServiceResult<WhatsAppStatusResponse>.Fail("WhatsApp log not found.", StatusCodes.Status404NotFound);
            }

            if (!string.IsNullOrWhiteSpace(log.MessageId) && WhatsAppStatus.IsPending(log.DeliveryStatus))
            {
                try
                {
                    ResolvedWhatsAppProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);
                    WhatsAppProviderStatusResult status = await resolved.Provider.GetStatusAsync(
                        log.MessageId, resolved.Configuration, cancellationToken);

                    if (!string.IsNullOrWhiteSpace(status.Status)
                        && !string.Equals(status.Status, log.DeliveryStatus, StringComparison.OrdinalIgnoreCase))
                    {
                        log.DeliveryStatus = status.Status;
                        log.DeliveredDate = status.DeliveredDate ?? log.DeliveredDate;
                        log.ReadDate = status.ReadDate ?? log.ReadDate;
                        log.ErrorMessage = status.ErrorMessage ?? log.ErrorMessage;
                        await _db.SaveChangesAsync(cancellationToken);

                        // Propagate the confirmed delivery to the recipient record.
                        await _recipients.UpdateDeliveryAsync(
                            log.CampaignId, log.ReferenceId, log.DeliveryStatus, log.SentDate, log.DeliveredDate, cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not refresh provider status for WhatsApp {WhatsAppLogId}.", whatsAppLogId);
                }
            }

            return ServiceResult<WhatsAppStatusResponse>.Ok(new WhatsAppStatusResponse
            {
                WhatsAppLogId = log.WhatsAppLogId,
                DeliveryStatus = log.DeliveryStatus,
                MessageId = log.MessageId,
                SentDate = log.SentDate,
                DeliveredDate = log.DeliveredDate,
                ReadDate = log.ReadDate,
                ErrorMessage = log.ErrorMessage,
            });
        }

        public async Task<ServiceResult<WhatsAppDeliveryReportResponse>> GetDeliveryReportAsync(
            int? campaignId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default)
        {
            IQueryable<WhatsAppLog> query = _db.WhatsAppLogs.AsNoTracking();

            if (campaignId is int cid)
            {
                query = query.Where(w => w.CampaignId == cid);
            }

            if (fromDate is DateTime from)
            {
                query = query.Where(w => w.SentDate >= from);
            }

            if (toDate is DateTime to)
            {
                query = query.Where(w => w.SentDate <= to);
            }

            List<WhatsAppStatusCount> byStatus = await query
                .GroupBy(w => w.DeliveryStatus ?? "Unknown")
                .Select(g => new WhatsAppStatusCount { Status = g.Key, Count = (long)g.Count() })
                .ToListAsync(cancellationToken);

            long total = byStatus.Sum(x => x.Count);
            long read = byStatus.Where(x => WhatsAppStatus.IsRead(x.Status)).Sum(x => x.Count);
            long delivered = byStatus.Where(x => WhatsAppStatus.IsDelivered(x.Status)).Sum(x => x.Count);
            long failed = byStatus.Where(x => WhatsAppStatus.IsFailed(x.Status)).Sum(x => x.Count);
            long pending = Math.Max(0, total - delivered - failed);

            var report = new WhatsAppDeliveryReportResponse
            {
                TotalSent = total,
                Delivered = delivered,
                Read = read,
                Pending = pending,
                Failed = failed,
                DeliveryRate = Percent(delivered, total),
                ReadRate = Percent(read, total),
                FailureRate = Percent(failed, total),
                ByStatus = byStatus.OrderByDescending(x => x.Count).ToList(),
            };

            return ServiceResult<WhatsAppDeliveryReportResponse>.Ok(report);
        }

        public async Task<ServiceResult<WhatsAppMessageResponse>> RetryAsync(
            long whatsAppLogId, int userId, CancellationToken cancellationToken = default)
        {
            WhatsAppLog? log = await _db.WhatsAppLogs
                .Include(w => w.Campaign)
                .FirstOrDefaultAsync(w => w.WhatsAppLogId == whatsAppLogId, cancellationToken);

            if (log is null)
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail("WhatsApp log not found.", StatusCodes.Status404NotFound);
            }

            if (!WhatsAppStatus.IsRetryable(log.DeliveryStatus))
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail(
                    "Only failed WhatsApp messages can be retried.", StatusCodes.Status409Conflict);
            }

            // A retry is a send too: a request not to be contacted made after the first attempt still applies.
            if (await _suppressions.IsSuppressedAsync(log.ReferenceId, SuppressionChannel.WhatsApp, cancellationToken))
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail("This person has asked not to be contacted on WhatsApp.", StatusCodes.Status409Conflict);
            }

            if (await _flags.IsFlaggedAsync(log.ReferenceId, SuppressionChannel.WhatsApp, cancellationToken))
            {
                return ServiceResult<WhatsAppMessageResponse>.Fail(NumberFlagMessages.Blocked, StatusCodes.Status409Conflict);
            }

            ResolvedWhatsAppProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);

            try
            {
                (bool ok, bool halted) = await ResendAsync(log, resolved, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                await _audit.LogAsync(userId, ok ? "RetryWhatsApp" : "RetryWhatsAppFailed",
                    nameof(WhatsAppLog), whatsAppLogId.ToString(), cancellationToken);

                if (halted)
                {
                    return ServiceResult<WhatsAppMessageResponse>.Fail(
                        log.ErrorMessage ?? "The WhatsApp gateway refused to send.", ProviderHaltedStatus);
                }

                return ok
                    ? ServiceResult<WhatsAppMessageResponse>.Ok(Map(log, log.Campaign?.CampaignName), "WhatsApp retry submitted.")
                    : ServiceResult<WhatsAppMessageResponse>.Fail(
                        log.ErrorMessage ?? "WhatsApp provider rejected the retry.", StatusCodes.Status502BadGateway);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "WhatsApp retry failed for {WhatsAppLogId}.", whatsAppLogId);
                return ServiceResult<WhatsAppMessageResponse>.Fail(
                    "WhatsApp provider failed during retry.", StatusCodes.Status502BadGateway);
            }
        }

        public async Task<ServiceResult<RetryFailedWhatsAppResponse>> RetryFailedAsync(
            RetryFailedWhatsAppRequest request, int userId, CancellationToken cancellationToken = default)
        {
            int batch = request.MaxMessages is int max
                ? Math.Clamp(max, 1, MaxRetryBatch)
                : DefaultRetryBatch;

            IQueryable<WhatsAppLog> query = _db.WhatsAppLogs
                .Where(w => w.DeliveryStatus != null && WhatsAppStatus.FailedStatuses.Contains(w.DeliveryStatus));

            if (request.CampaignId is int campaignId)
            {
                query = query.Where(w => w.CampaignId == campaignId);
            }

            List<WhatsAppLog> failed = await query
                .OrderBy(w => w.WhatsAppLogId)
                .Take(batch)
                .ToListAsync(cancellationToken);

            // People who have since asked not to be contacted are not retried.
            HashSet<string> optedOut = await _suppressions.GetSuppressedAsync(SuppressionChannel.WhatsApp, cancellationToken);
            failed = failed.Where(w => !optedOut.Contains(w.ReferenceId)).ToList();
            var wrongNumbers = await _flags.GetFlaggedAsync(SuppressionChannel.WhatsApp, cancellationToken);
            failed = failed.Where(w => !wrongNumbers.ContainsKey(w.ReferenceId)).ToList();

            ResolvedWhatsAppProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);

            int succeeded = 0;
            int attempted = 0;
            string? stoppedReason = null;
            foreach (WhatsAppLog log in failed)
            {
                attempted++;
                try
                {
                    (bool ok, bool halted) = await ResendAsync(log, resolved, cancellationToken);
                    if (ok)
                    {
                        succeeded++;
                    }

                    // Token, account or template trouble: the rest would fail the same way, so stop here.
                    if (halted)
                    {
                        stoppedReason = log.ErrorMessage;
                        break;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Bulk WhatsApp retry failed for {WhatsAppLogId}.", log.WhatsAppLogId);
                    log.DeliveryStatus = WhatsAppStatus.Failed;
                    log.ErrorMessage = "WhatsApp provider error during retry.";
                }
            }

            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "RetryFailedWhatsApp", nameof(WhatsAppLog),
                request.CampaignId?.ToString(), cancellationToken);

            string summary = $"Retried {attempted} failed message(s).";
            if (stoppedReason is not null)
            {
                summary += $" Stopped early: {stoppedReason}";
            }

            return ServiceResult<RetryFailedWhatsAppResponse>.Ok(new RetryFailedWhatsAppResponse
            {
                Attempted = attempted,
                Succeeded = succeeded,
                Failed = attempted - succeeded,
            }, summary);
        }

        public async Task<ServiceResult<IReadOnlyList<WhatsAppTemplateResponse>>> GetTemplatesAsync(
            int? providerId, CancellationToken cancellationToken = default)
        {
            try
            {
                ResolvedWhatsAppProvider resolved = await _providerResolver.ResolveAsync(providerId, cancellationToken);
                IReadOnlyList<WhatsAppTemplateInfo> templates =
                    await resolved.Provider.GetTemplatesAsync(resolved.Configuration, cancellationToken);

                IReadOnlyList<WhatsAppTemplateResponse> dto = templates
                    .Select(t => new WhatsAppTemplateResponse
                    {
                        Name = t.Name,
                        LanguageCode = t.LanguageCode,
                        Category = t.Category,
                        Body = t.Body,
                        ParameterCount = t.ParameterCount,
                    })
                    .ToList();

                return ServiceResult<IReadOnlyList<WhatsAppTemplateResponse>>.Ok(dto);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load WhatsApp templates.");
                return ServiceResult<IReadOnlyList<WhatsAppTemplateResponse>>.Fail(
                    "Unable to load WhatsApp templates from the provider.", StatusCodes.Status502BadGateway);
            }
        }

        public async Task<ServiceResult<WhatsAppTemplateCreateResponse>> CreateTemplateAsync(
            CreateWhatsAppTemplateRequest request, int userId, CancellationToken cancellationToken = default)
        {
            string name = request.Name.Trim();
            string category = string.IsNullOrWhiteSpace(request.Category) ? "UTILITY" : request.Category.Trim().ToUpperInvariant();

            if (request.Languages is null || request.Languages.Count == 0)
            {
                return ServiceResult<WhatsAppTemplateCreateResponse>.Fail(
                    "At least one language variant is required.", StatusCodes.Status400BadRequest);
            }

            ResolvedWhatsAppProvider resolved = await _providerResolver.ResolveAsync(request.ProviderId, cancellationToken);

            var response = new WhatsAppTemplateCreateResponse { Name = name };

            // WhatsApp templates are per-language: register each variant separately
            // under the shared template name, collecting a per-language outcome.
            foreach (WhatsAppTemplateLanguageInput lang in request.Languages)
            {
                string languageCode = string.IsNullOrWhiteSpace(lang.LanguageCode) ? "en" : lang.LanguageCode.Trim();

                (List<WhatsAppTemplateButton>? buttons, string? buttonError) = BuildButtons(lang.Buttons);
                if (buttonError is not null)
                {
                    response.Languages.Add(new WhatsAppTemplateLanguageResult
                    {
                        LanguageCode = languageCode,
                        Success = false,
                        ErrorMessage = buttonError,
                    });
                    continue;
                }

                (WhatsAppHeaderType headerType, string? headerError) = BuildHeaderType(lang);
                if (headerError is not null)
                {
                    response.Languages.Add(new WhatsAppTemplateLanguageResult
                    {
                        LanguageCode = languageCode,
                        Success = false,
                        ErrorMessage = headerError,
                    });
                    continue;
                }

                var draft = new WhatsAppTemplateDraft
                {
                    Name = name,
                    LanguageCode = languageCode,
                    Category = category,
                    Body = lang.Body,
                    HeaderType = headerType,
                    Header = headerType == WhatsAppHeaderType.Text ? lang.Header!.Trim() : null,
                    HeaderMediaFormat = headerType == WhatsAppHeaderType.Media ? lang.HeaderMediaFormat!.Trim().ToUpperInvariant() : null,
                    HeaderMediaHandle = headerType == WhatsAppHeaderType.Media ? lang.HeaderMediaHandle!.Trim() : null,
                    Footer = string.IsNullOrWhiteSpace(lang.Footer) ? null : lang.Footer.Trim(),
                    Example = lang.Example ?? new List<string>(),
                    Buttons = buttons!,
                };

                try
                {
                    WhatsAppTemplateCreateResult result =
                        await resolved.Provider.CreateTemplateAsync(draft, resolved.Configuration, cancellationToken);

                    response.Languages.Add(new WhatsAppTemplateLanguageResult
                    {
                        LanguageCode = languageCode,
                        Success = result.Success,
                        TemplateId = result.TemplateId,
                        Status = result.Status,
                        ErrorMessage = result.Success ? null : result.ErrorMessage,
                    });
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to create WhatsApp template {Template} ({Language}).", name, languageCode);
                    response.Languages.Add(new WhatsAppTemplateLanguageResult
                    {
                        LanguageCode = languageCode,
                        Success = false,
                        ErrorMessage = "Provider error while submitting this language.",
                    });
                }
            }

            int succeeded = response.Languages.Count(l => l.Success);
            await _audit.LogAsync(userId, "CreateWhatsAppTemplate", nameof(WhatsAppLog), name, cancellationToken);

            if (succeeded == 0)
            {
                return ServiceResult<WhatsAppTemplateCreateResponse>.Fail(
                    "The provider rejected every language variant. See the per-language details.",
                    StatusCodes.Status502BadGateway);
            }

            return ServiceResult<WhatsAppTemplateCreateResponse>.Ok(response,
                $"Submitted {succeeded} of {response.Languages.Count} language variant(s) for approval.");
        }

        /// <summary>
        /// Validates and converts a language's button inputs, enforcing Meta's
        /// per-type limits for template BUTTONS components (10 quick-reply, 1 phone,
        /// 2 URL — see
        /// https://developers.facebook.com/documentation/business-messaging/whatsapp/templates/components#buttons)
        /// and the requirement that same-type buttons stay contiguous — an
        /// interleaved order is rejected here with a clear message instead of
        /// surfacing an opaque provider error.
        /// </summary>
        private static (List<WhatsAppTemplateButton>? Buttons, string? Error) BuildButtons(
            List<WhatsAppTemplateButtonInput>? inputs)
        {
            if (inputs is null || inputs.Count == 0)
            {
                return (new List<WhatsAppTemplateButton>(), null);
            }

            var buttons = new List<WhatsAppTemplateButton>();
            foreach (WhatsAppTemplateButtonInput input in inputs)
            {
                string text = (input.Text ?? string.Empty).Trim();
                if (text.Length == 0 || text.Length > 25)
                {
                    return (null, "Each button label must be 1–25 characters.");
                }

                if (!Enum.TryParse(input.Type, ignoreCase: true, out WhatsAppButtonType type))
                {
                    return (null, $"Unknown button type '{input.Type}'.");
                }

                if (type == WhatsAppButtonType.PhoneNumber && string.IsNullOrWhiteSpace(input.PhoneNumber))
                {
                    return (null, "A Call Phone Number button requires a phone number.");
                }

                if (type == WhatsAppButtonType.Url && string.IsNullOrWhiteSpace(input.Url))
                {
                    return (null, "A Visit Website button requires a URL.");
                }

                buttons.Add(new WhatsAppTemplateButton
                {
                    Type = type,
                    Text = text,
                    PhoneNumber = type == WhatsAppButtonType.PhoneNumber ? input.PhoneNumber!.Trim() : null,
                    Url = type == WhatsAppButtonType.Url ? input.Url!.Trim() : null,
                });
            }

            int quickReplyCount = buttons.Count(b => b.Type == WhatsAppButtonType.QuickReply);
            int phoneCount = buttons.Count(b => b.Type == WhatsAppButtonType.PhoneNumber);
            int urlCount = buttons.Count(b => b.Type == WhatsAppButtonType.Url);

            if (quickReplyCount > 10)
            {
                return (null, "A template may have at most 10 quick-reply buttons.");
            }

            if (phoneCount > 1)
            {
                return (null, "A template may have at most 1 Call Phone Number button.");
            }

            if (urlCount > 2)
            {
                return (null, "A template may have at most 2 Visit Website buttons.");
            }

            // Meta rejects an interleaved order: quick-reply buttons must form one
            // contiguous run and call-to-action (phone/URL) buttons the other.
            int groupChanges = 0;
            bool? lastWasQuickReply = null;
            foreach (WhatsAppTemplateButton button in buttons)
            {
                bool isQuickReply = button.Type == WhatsAppButtonType.QuickReply;
                if (lastWasQuickReply is not null && lastWasQuickReply != isQuickReply)
                {
                    groupChanges++;
                }

                lastWasQuickReply = isQuickReply;
            }

            if (groupChanges > 1)
            {
                return (null, "Quick-reply buttons and call-to-action buttons (Call/Website) must each be grouped together, not interleaved.");
            }

            return (buttons, null);
        }

        private static readonly string[] ValidMediaFormats = { "IMAGE", "VIDEO", "DOCUMENT" };

        /// <summary>
        /// Resolves and validates a language's header type, ensuring the fields the
        /// chosen type actually needs are present (Text needs text; Media needs a
        /// format and an already-obtained media handle; None/Location need nothing else).
        /// </summary>
        private static (WhatsAppHeaderType Type, string? Error) BuildHeaderType(WhatsAppTemplateLanguageInput lang)
        {
            string raw = string.IsNullOrWhiteSpace(lang.HeaderType) ? "None" : lang.HeaderType.Trim();
            if (!Enum.TryParse(raw, ignoreCase: true, out WhatsAppHeaderType type))
            {
                return (WhatsAppHeaderType.None, $"Unknown header type '{lang.HeaderType}'.");
            }

            switch (type)
            {
                case WhatsAppHeaderType.Text when string.IsNullOrWhiteSpace(lang.Header):
                    return (type, "A Text header requires header text.");

                case WhatsAppHeaderType.Media when string.IsNullOrWhiteSpace(lang.HeaderMediaHandle):
                    return (type, "A Media header requires a media handle (upload the sample asset first).");

                case WhatsAppHeaderType.Media when !ValidMediaFormats.Contains(
                    (lang.HeaderMediaFormat ?? string.Empty).Trim().ToUpperInvariant()):
                    return (type, "A Media header's format must be Image, Video or Document.");

                default:
                    return (type, null);
            }
        }

        public async Task<ServiceResult<PagedResult<WhatsAppMessageResponse>>> GetLogsAsync(
            WhatsAppLogQueryParameters parameters, CancellationToken cancellationToken = default)
        {
            IQueryable<WhatsAppLog> query = _db.WhatsAppLogs.AsNoTracking();

            if (parameters.CampaignId is int campaignId)
            {
                query = query.Where(w => w.CampaignId == campaignId);
            }

            if (!string.IsNullOrWhiteSpace(parameters.Status))
            {
                string status = parameters.Status.Trim();
                query = query.Where(w => w.DeliveryStatus == status);
            }

            if (!string.IsNullOrWhiteSpace(parameters.TemplateName))
            {
                string template = parameters.TemplateName.Trim();
                query = query.Where(w => w.TemplateName == template);
            }

            if (parameters.FromDate is DateTime fromDate)
            {
                query = query.Where(w => w.SentDate >= fromDate);
            }

            if (parameters.ToDate is DateTime toDate)
            {
                query = query.Where(w => w.SentDate <= toDate);
            }

            if (!string.IsNullOrWhiteSpace(parameters.Search))
            {
                string term = parameters.Search.Trim();
                query = query.Where(w =>
                    w.ReferenceId.Contains(term)
                    || (w.MessageId != null && w.MessageId.Contains(term))
                    || (w.TemplateName != null && w.TemplateName.Contains(term)));
            }

            int totalCount = await query.CountAsync(cancellationToken);

            query = ApplyLogSort(query, parameters);

            List<WhatsAppMessageResponse> items = await query
                .Skip((parameters.Page - 1) * parameters.PageSize)
                .Take(parameters.PageSize)
                .Select(w => new WhatsAppMessageResponse
                {
                    WhatsAppLogId = w.WhatsAppLogId,
                    CampaignId = w.CampaignId,
                    CampaignName = w.Campaign.CampaignName,
                    ReferenceId = w.ReferenceId,
                    MessageId = w.MessageId,
                    TemplateName = w.TemplateName,
                    DeliveryStatus = w.DeliveryStatus,
                    SentDate = w.SentDate,
                    DeliveredDate = w.DeliveredDate,
                    ReadDate = w.ReadDate,
                    ErrorMessage = w.ErrorMessage,
                })
                .ToListAsync(cancellationToken);

            var paged = new PagedResult<WhatsAppMessageResponse>(items, parameters.Page, parameters.PageSize, totalCount);
            return ServiceResult<PagedResult<WhatsAppMessageResponse>>.Ok(paged);
        }

        private static IQueryable<WhatsAppLog> ApplyLogSort(IQueryable<WhatsAppLog> query, WhatsAppLogQueryParameters p)
        {
            bool desc = p.SortDescending;
            return (p.SortBy?.Trim().ToLowerInvariant()) switch
            {
                "campaignid" => desc ? query.OrderByDescending(w => w.CampaignId) : query.OrderBy(w => w.CampaignId),
                "status" or "deliverystatus" => desc
                    ? query.OrderByDescending(w => w.DeliveryStatus)
                    : query.OrderBy(w => w.DeliveryStatus),
                "delivereddate" => desc ? query.OrderByDescending(w => w.DeliveredDate) : query.OrderBy(w => w.DeliveredDate),
                "readdate" => desc ? query.OrderByDescending(w => w.ReadDate) : query.OrderBy(w => w.ReadDate),
                "whatsapplogid" => desc ? query.OrderByDescending(w => w.WhatsAppLogId) : query.OrderBy(w => w.WhatsAppLogId),
                _ => desc ? query.OrderByDescending(w => w.SentDate) : query.OrderBy(w => w.SentDate),
            };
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
                WhatsAppLog? log = update.LogId is long logId
                    ? await _db.WhatsAppLogs.FirstOrDefaultAsync(w => w.WhatsAppLogId == logId, cancellationToken)
                    : await _db.WhatsAppLogs.FirstOrDefaultAsync(w => w.MessageId == update.ProviderMessageId, cancellationToken);

                if (log is null)
                {
                    _logger.LogWarning("WhatsApp delivery report for unknown message id {MessageId}.", update.ProviderMessageId);
                    continue;
                }

                // A late callback from an earlier attempt of a message that has since been sent again.
                if (update.AttemptStamp is long stamp
                    && log.SentDate is DateTime sent
                    && WhatsAppCallbackData.ToUnixSeconds(sent) != stamp)
                {
                    _logger.LogInformation("WhatsApp report for an earlier attempt of log {LogId} ignored.", log.WhatsAppLogId);
                    continue;
                }

                // A read receipt may arrive after delivered, so only block regressions
                // out of a terminal state or a no-op repeat of the same status.
                bool isReadUpgrade = WhatsAppStatus.IsRead(update.Status) && !WhatsAppStatus.IsRead(log.DeliveryStatus);
                if ((!WhatsAppStatus.IsPending(log.DeliveryStatus) && !isReadUpgrade)
                    || string.Equals(log.DeliveryStatus, update.Status, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                log.DeliveryStatus = update.Status;
                if (WhatsAppStatus.IsDelivered(update.Status))
                {
                    log.DeliveredDate ??= update.DeliveredDate ?? DateTime.UtcNow;
                }

                if (WhatsAppStatus.IsRead(update.Status))
                {
                    log.ReadDate ??= update.ReadDate ?? DateTime.UtcNow;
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

        public async Task<WhatsAppTemplateLanguages> CheckTemplateLanguagesAsync(
            string templateName, IReadOnlyCollection<string> languages, int? providerId,
            CancellationToken cancellationToken = default)
        {
            ResolvedWhatsAppProvider resolved = await _providerResolver.ResolveAsync(providerId, cancellationToken);

            var approved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var notApproved = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
            foreach (string language in languages.Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => l.Trim())
                         .Distinct(StringComparer.OrdinalIgnoreCase))
            {
                WhatsAppTemplateCheck check;
                try
                {
                    check = await resolved.Provider.CheckTemplateAsync(templateName, language, resolved.Configuration, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "WhatsApp template check failed for {Template} ({Language}).", templateName, language);
                    return new WhatsAppTemplateLanguages
                    {
                        Checked = true,
                        HaltReason = "Could not check the WhatsApp template with the provider. Try again later.",
                    };
                }

                switch (check.Outcome)
                {
                    case WhatsAppTemplateCheckOutcome.NotChecked:
                        return new WhatsAppTemplateLanguages { Checked = false };
                    case WhatsAppTemplateCheckOutcome.Halt:
                        return new WhatsAppTemplateLanguages { Checked = true, HaltReason = check.Detail ?? "The WhatsApp provider refused." };
                    case WhatsAppTemplateCheckOutcome.Approved:
                        approved.Add(language);
                        break;
                    default:
                        notApproved[language] = check.Detail;
                        break;
                }
            }

            return new WhatsAppTemplateLanguages { Checked = true, Approved = approved, NotApproved = notApproved };
        }

        public async Task<int> ApplyOptOutRepliesAsync(
            IReadOnlyList<WhatsAppInboundReply> optOutReplies, CancellationToken cancellationToken = default)
        {
            int recorded = 0;
            List<SidhCandidate>? candidates = null;

            foreach (WhatsAppInboundReply reply in optOutReplies)
            {
                var references = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                // A button tap or a quoted reply names the message it answers: that message's candidate.
                if (!string.IsNullOrWhiteSpace(reply.ContextMessageId))
                {
                    string? reference = await _db.WhatsAppLogs.AsNoTracking()
                        .Where(w => w.MessageId == reply.ContextMessageId)
                        .Select(w => w.ReferenceId)
                        .FirstOrDefaultAsync(cancellationToken);
                    if (reference is not null)
                    {
                        references.Add(reference);
                    }
                }

                // Otherwise the sender's number: every candidate with that number whom this app has sent WhatsApp to
                // (a shared family phone reaches them all, so they all stop). Numbers are never stored, so SIDH is asked.
                if (references.Count == 0 && LastTenDigits(reply.FromNumber) is { } number)
                {
                    try
                    {
                        candidates ??= (await _sidh.GetCandidatesAsync(cancellationToken)).ToList();
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "SIDH lookup failed while applying a WhatsApp opt-out reply.");
                        continue;
                    }

                    List<string> sameNumber = candidates
                        .Where(c => LastTenDigits(c.MobileNumber) == number)
                        .Select(c => c.ReferenceId)
                        .ToList();
                    if (sameNumber.Count > 0)
                    {
                        List<string> contacted = await _db.WhatsAppLogs.AsNoTracking()
                            .Where(w => sameNumber.Contains(w.ReferenceId))
                            .Select(w => w.ReferenceId)
                            .Distinct()
                            .ToListAsync(cancellationToken);
                        references.UnionWith(contacted);
                    }
                }

                if (references.Count == 0)
                {
                    // The number is not logged.
                    _logger.LogWarning("A WhatsApp opt-out reply could not be matched to a candidate this app has messaged.");
                    continue;
                }

                foreach (string reference in references)
                {
                    ServiceResult<DTOs.Suppressions.SuppressionResponse> added =
                        await _suppressions.AddFromWhatsAppReplyAsync(reference, cancellationToken);
                    if (added.Success)
                    {
                        recorded++;
                    }
                }
            }

            return recorded;
        }

        private static string? LastTenDigits(string? number)
        {
            string digits = new string((number ?? string.Empty).Where(char.IsDigit).ToArray());
            return digits.Length >= 10 ? digits[^10..] : null;
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>
        /// Resolves the candidate's mobile number from SIDH by ReferenceId. Returns
        /// sidhDown=true when SIDH is unreachable (vs. simply not found).
        /// </summary>
        /// <summary>
        /// The candidate from SIDH by ReferenceId, when they have a number. sidhDown=true when SIDH is unreachable
        /// (rather than the candidate simply not being found).
        /// </summary>
        private async Task<(SidhCandidate? candidate, bool sidhDown)> TryResolveCandidateAsync(
            string referenceId, CancellationToken cancellationToken)
        {
            try
            {
                SidhCandidate? candidate = await _sidh.GetCandidateByReferenceIdAsync(referenceId, cancellationToken);
                return candidate is null || string.IsNullOrWhiteSpace(candidate.MobileNumber)
                    ? (null, false)
                    : (candidate, false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH lookup failed for reference {ReferenceId}.", referenceId);
                return (null, true);
            }
        }

        private string PublicBaseUrl() => (_app.PublicBaseUrl ?? string.Empty).TrimEnd('/');

        /// <summary>
        /// Re-sends a log's template via the provider and updates the log in place: same template, the language the
        /// recipient was first sent in, the candidate's current details and the same form link. Halted is true when the
        /// provider said every following message would fail too.
        /// </summary>
        private async Task<(bool Ok, bool Halted)> ResendAsync(
            WhatsAppLog log, ResolvedWhatsAppProvider resolved, CancellationToken cancellationToken)
        {
            // Re-resolve the number from SIDH by ReferenceId (never stored locally).
            (SidhCandidate? candidate, _) = await TryResolveCandidateAsync(log.ReferenceId, cancellationToken);
            if (candidate is null)
            {
                log.DeliveryStatus = WhatsAppStatus.Failed;
                log.ErrorMessage = "Candidate could not be resolved from SIDH.";
                return (false, false);
            }

            // Reuse the link already handed to this candidate (or mint one if none exists).
            string? channel = await _db.Campaigns.AsNoTracking()
                .Where(c => c.CampaignId == log.CampaignId)
                .Select(c => c.Channel)
                .FirstOrDefaultAsync(cancellationToken);
            string? formLinkCode = await EnsureFormLinkCodeAsync(
                log.CampaignId, log.ReferenceId, channel, cancellationToken);

            // The language the recipient was sent in the first time (recorded on the recipient), English if none.
            string? language = await _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.CampaignId == log.CampaignId && r.ReferenceId == log.ReferenceId)
                .Select(r => r.Language)
                .FirstOrDefaultAsync(cancellationToken);

            DateTime attempt = WhatsAppCallbackData.AttemptTime();
            WhatsAppProviderResult result = await resolved.Provider.SendAsync(
                new WhatsAppProviderMessage
                {
                    MobileNumber = candidate.MobileNumber!,
                    TemplateName = log.TemplateName ?? string.Empty,
                    LanguageCode = string.IsNullOrWhiteSpace(language) ? "en" : language.Trim(),
                    ReferenceId = log.ReferenceId,
                    Token = log.Token,
                    FormLinkCode = formLinkCode,
                    CallbackData = WhatsAppCallbackData.Format(log.WhatsAppLogId, attempt),
                    Variables = TemplateVariables.ForCandidate(candidate, PublicBaseUrl(), log.Token),
                },
                resolved.Configuration,
                cancellationToken);

            log.MessageId = result.ProviderMessageId ?? log.MessageId;
            log.DeliveryStatus = result.Success ? result.Status : WhatsAppStatus.Failed;
            log.SentDate = result.Success ? attempt : log.SentDate;
            log.DeliveredDate = null;
            log.ReadDate = null;
            log.ErrorMessage = result.Success ? null : result.ErrorMessage;
            return (result.Success, !result.Success && result.StopSending);
        }

        /// <summary>
        /// Returns the recipient's stored form-link code, minting and saving one when
        /// the row has none. The same encoded value the dialer push hands
        /// out: campaign + reference + channel sealed by IFormLinkProtector, so a
        /// submission from the link reconciles to this campaign. Stored because
        /// Protect() re-mints a different string each call, and the candidate must
        /// keep holding the one link that was actually delivered.
        /// </summary>
        private async Task<string?> EnsureFormLinkCodeAsync(
            int campaignId, string referenceId, string? channel, CancellationToken cancellationToken)
        {
            CampaignRecipient? row = await _db.CampaignRecipients
                .FirstOrDefaultAsync(r => r.CampaignId == campaignId && r.ReferenceId == referenceId, cancellationToken);

            if (row is null)
            {
                return null;
            }

            if (string.IsNullOrWhiteSpace(row.FormLinkCode))
            {
                row.FormLinkCode = _links.Protect(campaignId, referenceId, channel, isAgent: false);
                await _db.SaveChangesAsync(cancellationToken);
            }

            return row.FormLinkCode;
        }

        private static async Task<bool> TemplateExistsAsync(
            ResolvedWhatsAppProvider resolved, string templateName, CancellationToken cancellationToken)
        {
            IReadOnlyList<WhatsAppTemplateInfo> templates =
                await resolved.Provider.GetTemplatesAsync(resolved.Configuration, cancellationToken);

            // If the provider can't enumerate templates, don't block the send.
            return templates.Count == 0
                   || templates.Any(t => string.Equals(t.Name, templateName, StringComparison.OrdinalIgnoreCase));
        }

        private static WhatsAppMessageResponse Map(WhatsAppLog log, string? campaignName) => new()
        {
            WhatsAppLogId = log.WhatsAppLogId,
            CampaignId = log.CampaignId,
            CampaignName = campaignName,
            ReferenceId = log.ReferenceId,
            MessageId = log.MessageId,
            TemplateName = log.TemplateName,
            DeliveryStatus = log.DeliveryStatus,
            SentDate = log.SentDate,
            DeliveredDate = log.DeliveredDate,
            ReadDate = log.ReadDate,
            ErrorMessage = log.ErrorMessage,
        };

        private static double Percent(long part, long total) =>
            total == 0 ? 0 : Math.Round((double)part / total * 100, 1);
    }
}
