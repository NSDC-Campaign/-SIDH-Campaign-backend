using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.Ivrs;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Ivrs;

namespace SIDH_Api.Services
{
    /// <summary>
    /// IVRS orchestration: launch outbound call batches via a resolved provider,
    /// persist campaign-scoped call logs, expose status/reports/analytics, retry
    /// failed calls (single or bulk), and record callback requests — writing an
    /// audit trail throughout. Returns DTOs only.
    /// </summary>
    public class IvrsService : IIvrsService
    {
        private const int MaxRecipientsPerCampaign = 500;
        private const int DefaultRetryBatch = 50;
        private const int MaxRetryBatch = 200;
        private const int MaxCallbackList = 200;
        private const int TrendDays = 30;

        private readonly SidhContext _db;
        private readonly IIvrsProviderResolver _providerResolver;
        private readonly ICampaignRecipientService _recipients;
        private readonly ISidhCandidateService _sidh;
        private readonly IAuditService _audit;
        private readonly ISuppressionService _suppressions;
        private readonly INumberFlagService _flags;
        private readonly ILogger<IvrsService> _logger;

        public IvrsService(
            SidhContext db,
            IIvrsProviderResolver providerResolver,
            ICampaignRecipientService recipients,
            ISidhCandidateService sidh,
            IAuditService audit,
            ISuppressionService suppressions,
            INumberFlagService flags,
            ILogger<IvrsService> logger)
        {
            _db = db;
            _providerResolver = providerResolver;
            _recipients = recipients;
            _sidh = sidh;
            _audit = audit;
            _suppressions = suppressions;
            _flags = flags;
            _logger = logger;
        }

        public async Task<ServiceResult<CreateCallCampaignResponse>> CreateCallCampaignAsync(
            CreateCallCampaignRequest request, int userId, CancellationToken cancellationToken = default)
        {
            if (request.Recipients.Count > MaxRecipientsPerCampaign)
            {
                return ServiceResult<CreateCallCampaignResponse>.Fail(
                    $"A call campaign is limited to {MaxRecipientsPerCampaign} recipients per request.",
                    StatusCodes.Status400BadRequest);
            }

            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == request.CampaignId, cancellationToken);

            if (campaign is null)
            {
                return ServiceResult<CreateCallCampaignResponse>.Fail(
                    $"Campaign {request.CampaignId} was not found.", StatusCodes.Status404NotFound);
            }

            // Existing is not the same as active: a stopped or completed campaign
            // must not reach a candidate, checked server-side on every request so a
            // captured request cannot be replayed (security assessment finding 14).
            if (!CampaignStatus.CanSend(campaign.Status))
            {
                _logger.LogWarning(
                    "IVRS call refused: campaign {CampaignId} is {Status}.", campaign.CampaignId, campaign.Status);
                return ServiceResult<CreateCallCampaignResponse>.Fail(
                    CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            // Do-not-contact list: people who asked not to be called are dropped before anyone is dialled.
            HashSet<string> optedOut = await _suppressions.GetSuppressedAsync(SuppressionChannel.Voice, cancellationToken);
            if (request.Recipients.Any(r => optedOut.Contains(r.ReferenceId?.Trim() ?? string.Empty)))
            {
                request.Recipients = request.Recipients
                    .Where(r => !optedOut.Contains(r.ReferenceId?.Trim() ?? string.Empty))
                    .ToList();
                if (request.Recipients.Count == 0)
                {
                    return ServiceResult<CreateCallCampaignResponse>.Fail(
                        "Everyone selected has asked not to be called, so no calls were made.", StatusCodes.Status400BadRequest);
                }
            }

            // Wrong-number flags: those calls would reach someone else.
            var wrongNumbers = await _flags.GetFlaggedAsync(SuppressionChannel.Voice, cancellationToken);
            if (request.Recipients.Any(r => wrongNumbers.ContainsKey(r.ReferenceId?.Trim() ?? string.Empty)))
            {
                request.Recipients = request.Recipients
                    .Where(r => !wrongNumbers.ContainsKey(r.ReferenceId?.Trim() ?? string.Empty))
                    .ToList();
                if (request.Recipients.Count == 0)
                {
                    return ServiceResult<CreateCallCampaignResponse>.Fail(
                        "Everyone selected has a number flagged as wrong, so no calls were made.", StatusCodes.Status400BadRequest);
                }
            }

            ResolvedIvrsProvider resolved = await _providerResolver.ResolveAsync(request.ProviderId, cancellationToken);

            var calls = new List<Ivrslog>(request.Recipients.Count);
            int initiated = 0;

            foreach (CallRecipientInput recipient in request.Recipients)
            {
                // Create (or reuse) the recipient with a secure token BEFORE dialling.
                RecipientHandle handle = await _recipients.EnsureRecipientAsync(
                    campaign.CampaignId, recipient.ReferenceId, userId, cancellationToken: cancellationToken);

                var log = new Ivrslog
                {
                    CampaignId = campaign.CampaignId,
                    ReferenceId = handle.ReferenceId,
                    Token = handle.Token,
                    CallStatus = IvrsCallStatus.Pending,
                };

                // Resolve the candidate's number from SIDH in real time (never stored).
                (bool resolvedOk, string? mobileNumber, _) =
                    await TryResolveMobileAsync(handle.ReferenceId, cancellationToken);

                if (!resolvedOk)
                {
                    log.CallStatus = IvrsCallStatus.Failed;
                }
                else
                {
                    try
                    {
                        if (await DialAsync(log, resolved, mobileNumber!, cancellationToken))
                        {
                            initiated++;
                        }
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "IVRS dial failed for campaign {CampaignId} ref {ReferenceId}.",
                            request.CampaignId, log.ReferenceId);
                        log.CallStatus = IvrsCallStatus.Failed;
                    }
                }

                calls.Add(log);

                // Reflect the call outcome on the recipient.
                await _recipients.UpdateDeliveryAsync(
                    campaign.CampaignId, handle.ReferenceId, log.CallStatus, log.StartedOn, null, cancellationToken);
            }

            _db.Ivrslogs.AddRange(calls);
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "CreateCallCampaign", nameof(Ivrslog),
                campaign.CampaignId.ToString(), cancellationToken);

            var response = new CreateCallCampaignResponse
            {
                CampaignId = campaign.CampaignId,
                TotalRequested = request.Recipients.Count,
                Initiated = initiated,
                Failed = request.Recipients.Count - initiated,
                Calls = calls.Select(c => Map(c, campaign.CampaignName)).ToList(),
            };

            return ServiceResult<CreateCallCampaignResponse>.Ok(response, $"Initiated {initiated} of {request.Recipients.Count} call(s).");
        }

        public async Task<ServiceResult<IvrsCallResponse>> RetryCallAsync(
            long ivrsLogId, int userId, CancellationToken cancellationToken = default)
        {
            Ivrslog? log = await _db.Ivrslogs
                .Include(i => i.Campaign)
                .FirstOrDefaultAsync(i => i.IvrslogId == ivrsLogId, cancellationToken);

            if (log is null)
            {
                return ServiceResult<IvrsCallResponse>.Fail("Call record not found.", StatusCodes.Status404NotFound);
            }

            if (!IvrsCallStatus.IsRetryable(log.CallStatus))
            {
                return ServiceResult<IvrsCallResponse>.Fail(
                    "Only failed or unanswered calls can be retried.", StatusCodes.Status409Conflict);
            }

            // A retry is a call too: a request not to be contacted made after the first attempt still applies.
            if (await _suppressions.IsSuppressedAsync(log.ReferenceId, SuppressionChannel.Voice, cancellationToken))
            {
                return ServiceResult<IvrsCallResponse>.Fail("This person has asked not to be called.", StatusCodes.Status409Conflict);
            }

            if (await _flags.IsFlaggedAsync(log.ReferenceId, SuppressionChannel.Voice, cancellationToken))
            {
                return ServiceResult<IvrsCallResponse>.Fail(NumberFlagMessages.Blocked, StatusCodes.Status409Conflict);
            }

            ResolvedIvrsProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);

            // Re-resolve the number from SIDH by ReferenceId (never stored locally).
            (bool resolvedOk, string? mobileNumber, bool sidhDown) =
                await TryResolveMobileAsync(log.ReferenceId, cancellationToken);
            if (!resolvedOk)
            {
                log.CallStatus = IvrsCallStatus.Failed;
                await _db.SaveChangesAsync(cancellationToken);
                await _recipients.UpdateDeliveryAsync(
                    log.CampaignId, log.ReferenceId, IvrsCallStatus.Failed, null, null, cancellationToken);
                return ServiceResult<IvrsCallResponse>.Fail(
                    sidhDown
                        ? "Could not reach SIDH to resolve the candidate."
                        : $"Candidate '{log.ReferenceId}' has no reachable number in SIDH.",
                    sidhDown ? StatusCodes.Status502BadGateway : StatusCodes.Status404NotFound);
            }

            try
            {
                bool ok = await DialAsync(log, resolved, mobileNumber!, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
                await _audit.LogAsync(userId, ok ? "RetryCall" : "RetryCallFailed",
                    nameof(Ivrslog), ivrsLogId.ToString(), cancellationToken);

                return ok
                    ? ServiceResult<IvrsCallResponse>.Ok(Map(log, log.Campaign?.CampaignName), "Call retry initiated.")
                    : ServiceResult<IvrsCallResponse>.Fail("IVRS provider rejected the retry.", StatusCodes.Status502BadGateway);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "IVRS retry failed for {IvrsLogId}.", ivrsLogId);
                return ServiceResult<IvrsCallResponse>.Fail(
                    "IVRS provider failed during retry.", StatusCodes.Status502BadGateway);
            }
        }

        public async Task<ServiceResult<RetryCallsResponse>> RetryCallsAsync(
            RetryCallsRequest request, int userId, CancellationToken cancellationToken = default)
        {
            int batch = request.MaxCalls is int max ? Math.Clamp(max, 1, MaxRetryBatch) : DefaultRetryBatch;

            IQueryable<Ivrslog> query = _db.Ivrslogs
                .Where(i => i.CallStatus != null && IvrsCallStatus.RetryableStatuses.Contains(i.CallStatus));

            if (request.CampaignId is int campaignId)
            {
                query = query.Where(i => i.CampaignId == campaignId);
            }

            List<Ivrslog> retryable = await query
                .OrderBy(i => i.IvrslogId)
                .Take(batch)
                .ToListAsync(cancellationToken);

            // People who have since asked not to be called are not retried.
            HashSet<string> optedOutVoice = await _suppressions.GetSuppressedAsync(SuppressionChannel.Voice, cancellationToken);
            retryable = retryable.Where(i => !optedOutVoice.Contains(i.ReferenceId)).ToList();
            var wrongNumbers = await _flags.GetFlaggedAsync(SuppressionChannel.Voice, cancellationToken);
            retryable = retryable.Where(i => !wrongNumbers.ContainsKey(i.ReferenceId)).ToList();

            ResolvedIvrsProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);

            int succeeded = 0;
            foreach (Ivrslog log in retryable)
            {
                try
                {
                    (bool resolvedOk, string? mobileNumber, _) =
                        await TryResolveMobileAsync(log.ReferenceId, cancellationToken);
                    if (!resolvedOk)
                    {
                        log.CallStatus = IvrsCallStatus.Failed;
                        continue;
                    }

                    if (await DialAsync(log, resolved, mobileNumber!, cancellationToken))
                    {
                        succeeded++;
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Bulk IVRS retry failed for {IvrsLogId}.", log.IvrslogId);
                    log.CallStatus = IvrsCallStatus.Failed;
                }
            }

            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "RetryCalls", nameof(Ivrslog),
                request.CampaignId?.ToString(), cancellationToken);

            return ServiceResult<RetryCallsResponse>.Ok(new RetryCallsResponse
            {
                Attempted = retryable.Count,
                Succeeded = succeeded,
                Failed = retryable.Count - succeeded,
            }, $"Retried {retryable.Count} call(s).");
        }

        public async Task<ServiceResult<IvrsCallStatusResponse>> GetCallStatusAsync(
            long ivrsLogId, CancellationToken cancellationToken = default)
        {
            Ivrslog? log = await _db.Ivrslogs.FirstOrDefaultAsync(i => i.IvrslogId == ivrsLogId, cancellationToken);
            if (log is null)
            {
                return ServiceResult<IvrsCallStatusResponse>.Fail("Call record not found.", StatusCodes.Status404NotFound);
            }

            // Refresh from the provider while the call is still active.
            if (!string.IsNullOrWhiteSpace(log.CallId) && IvrsCallStatus.IsActive(log.CallStatus))
            {
                try
                {
                    ResolvedIvrsProvider resolved = await _providerResolver.ResolveAsync(cancellationToken: cancellationToken);
                    IvrsProviderStatusResult status = await resolved.Provider.GetStatusAsync(
                        log.CallId, resolved.Configuration, cancellationToken);

                    if (!string.IsNullOrWhiteSpace(status.Status)
                        && !string.Equals(status.Status, log.CallStatus, StringComparison.OrdinalIgnoreCase))
                    {
                        log.CallStatus = status.Status;
                        log.DurationSeconds = status.DurationSeconds ?? log.DurationSeconds;
                        log.RecordingUrl = status.RecordingUrl ?? log.RecordingUrl;
                        log.StartedOn = status.StartedOn ?? log.StartedOn;
                        log.EndedOn = status.EndedOn ?? log.EndedOn;
                        await _db.SaveChangesAsync(cancellationToken);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not refresh provider status for call {IvrsLogId}.", ivrsLogId);
                }
            }

            return ServiceResult<IvrsCallStatusResponse>.Ok(new IvrsCallStatusResponse
            {
                IvrsLogId = log.IvrslogId,
                CallStatus = log.CallStatus,
                CallId = log.CallId,
                DurationSeconds = log.DurationSeconds,
                RecordingUrl = log.RecordingUrl,
                StartedOn = log.StartedOn,
                EndedOn = log.EndedOn,
            });
        }

        public async Task<ServiceResult<PagedResult<IvrsCallResponse>>> GetReportsAsync(
            IvrsReportQueryParameters parameters, CancellationToken cancellationToken = default)
        {
            IQueryable<Ivrslog> query = _db.Ivrslogs.AsNoTracking();

            if (parameters.CampaignId is int campaignId)
            {
                query = query.Where(i => i.CampaignId == campaignId);
            }

            if (!string.IsNullOrWhiteSpace(parameters.Status))
            {
                string status = parameters.Status.Trim();
                query = query.Where(i => i.CallStatus == status);
            }

            if (parameters.FromDate is DateTime fromDate)
            {
                query = query.Where(i => i.StartedOn >= fromDate);
            }

            if (parameters.ToDate is DateTime toDate)
            {
                query = query.Where(i => i.StartedOn <= toDate);
            }

            if (!string.IsNullOrWhiteSpace(parameters.Search))
            {
                string term = parameters.Search.Trim();
                query = query.Where(i =>
                    i.ReferenceId.Contains(term) || (i.CallId != null && i.CallId.Contains(term)));
            }

            int totalCount = await query.CountAsync(cancellationToken);

            query = ApplySort(query, parameters);

            List<IvrsCallResponse> items = await query
                .Skip((parameters.Page - 1) * parameters.PageSize)
                .Take(parameters.PageSize)
                .Select(i => new IvrsCallResponse
                {
                    IvrsLogId = i.IvrslogId,
                    CampaignId = i.CampaignId,
                    CampaignName = i.Campaign.CampaignName,
                    ReferenceId = i.ReferenceId,
                    CallId = i.CallId,
                    CallStatus = i.CallStatus,
                    DurationSeconds = i.DurationSeconds,
                    RecordingUrl = i.RecordingUrl,
                    StartedOn = i.StartedOn,
                    EndedOn = i.EndedOn,
                })
                .ToListAsync(cancellationToken);

            var paged = new PagedResult<IvrsCallResponse>(items, parameters.Page, parameters.PageSize, totalCount);
            return ServiceResult<PagedResult<IvrsCallResponse>>.Ok(paged);
        }

        public async Task<ServiceResult<IvrsAnalyticsResponse>> GetAnalyticsAsync(
            int? campaignId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default)
        {
            IQueryable<Ivrslog> query = _db.Ivrslogs.AsNoTracking()
                .Where(i => i.CallStatus != IvrsCallStatus.CallbackRequested);

            if (campaignId is int cid)
            {
                query = query.Where(i => i.CampaignId == cid);
            }

            if (fromDate is DateTime from)
            {
                query = query.Where(i => i.StartedOn >= from);
            }

            if (toDate is DateTime to)
            {
                query = query.Where(i => i.StartedOn <= to);
            }

            List<IvrsStatusCount> byStatus = await query
                .GroupBy(i => i.CallStatus ?? "Unknown")
                .Select(g => new IvrsStatusCount { Status = g.Key, Count = (long)g.Count() })
                .ToListAsync(cancellationToken);

            long total = byStatus.Sum(x => x.Count);
            long completed = byStatus.Where(x => IvrsCallStatus.IsCompleted(x.Status)).Sum(x => x.Count);
            long failed = byStatus.Where(x => IvrsCallStatus.IsFailed(x.Status)).Sum(x => x.Count);
            long missed = byStatus.Where(x => IvrsCallStatus.IsMissed(x.Status)).Sum(x => x.Count);

            long totalDuration = await query
                .Where(i => i.DurationSeconds != null)
                .SumAsync(i => (long)i.DurationSeconds!.Value, cancellationToken);
            double? avgDuration = await query
                .Where(i => i.DurationSeconds != null)
                .AverageAsync(i => (double?)i.DurationSeconds!.Value, cancellationToken);

            DateTime since = DateTime.UtcNow.Date.AddDays(-(TrendDays - 1));
            Dictionary<DateTime, long> perDay = await query
                .Where(i => i.StartedOn != null && i.StartedOn >= since)
                .GroupBy(i => i.StartedOn!.Value.Date)
                .Select(g => new DayCount { Day = g.Key, Count = (long)g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count, cancellationToken);

            var response = new IvrsAnalyticsResponse
            {
                TotalCalls = total,
                Completed = completed,
                Failed = failed,
                Missed = missed,
                ConnectRate = Percent(completed, total),
                TotalDurationSeconds = totalDuration,
                AverageDurationSeconds = Math.Round(avgDuration ?? 0, 1),
                ByStatus = byStatus.OrderByDescending(x => x.Count).ToList(),
                CallsOverTime = BuildDailySeries(perDay, since, TrendDays),
            };

            return ServiceResult<IvrsAnalyticsResponse>.Ok(response);
        }

        public async Task<ServiceResult<IvrsCallResponse>> CreateCallbackRequestAsync(
            CallbackRequestInput request, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == request.CampaignId, cancellationToken);

            if (campaign is null)
            {
                return ServiceResult<IvrsCallResponse>.Fail(
                    $"Campaign {request.CampaignId} was not found.", StatusCodes.Status404NotFound);
            }

            // Existing is not the same as active: a stopped or completed campaign
            // must not reach a candidate, checked server-side on every request so a
            // captured request cannot be replayed (security assessment finding 14).
            if (!CampaignStatus.CanSend(campaign.Status))
            {
                _logger.LogWarning(
                    "IVRS callback refused: campaign {CampaignId} is {Status}.", campaign.CampaignId, campaign.Status);
                return ServiceResult<IvrsCallResponse>.Fail(
                    CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            string token = Guid.NewGuid().ToString("N");
            var log = new Ivrslog
            {
                CampaignId = campaign.CampaignId,
                ReferenceId = string.IsNullOrWhiteSpace(request.ReferenceId)
                    ? $"CB-{token[..12].ToUpperInvariant()}"
                    : request.ReferenceId.Trim(),
                Token = token,
                CallStatus = IvrsCallStatus.CallbackRequested,
                StartedOn = DateTime.UtcNow,
            };

            _db.Ivrslogs.Add(log);
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "CallbackRequested", nameof(Ivrslog),
                log.IvrslogId.ToString(), cancellationToken);

            return ServiceResult<IvrsCallResponse>.Ok(Map(log, campaign.CampaignName), "Callback request recorded.");
        }

        public async Task<ServiceResult<IReadOnlyList<IvrsCallResponse>>> GetCallbackRequestsAsync(
            int? campaignId, CancellationToken cancellationToken = default)
        {
            IQueryable<Ivrslog> query = _db.Ivrslogs.AsNoTracking()
                .Where(i => i.CallStatus == IvrsCallStatus.CallbackRequested);

            if (campaignId is int cid)
            {
                query = query.Where(i => i.CampaignId == cid);
            }

            List<IvrsCallResponse> items = await query
                .OrderByDescending(i => i.IvrslogId)
                .Take(MaxCallbackList)
                .Select(i => new IvrsCallResponse
                {
                    IvrsLogId = i.IvrslogId,
                    CampaignId = i.CampaignId,
                    CampaignName = i.Campaign.CampaignName,
                    ReferenceId = i.ReferenceId,
                    CallId = i.CallId,
                    CallStatus = i.CallStatus,
                    DurationSeconds = i.DurationSeconds,
                    RecordingUrl = i.RecordingUrl,
                    StartedOn = i.StartedOn,
                    EndedOn = i.EndedOn,
                })
                .ToListAsync(cancellationToken);

            return ServiceResult<IReadOnlyList<IvrsCallResponse>>.Ok(items);
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>
        /// Resolves the candidate's mobile number from SIDH by ReferenceId. Returns
        /// sidhDown=true when SIDH is unreachable (vs. simply not found).
        /// </summary>
        private async Task<(bool ok, string? mobile, bool sidhDown)> TryResolveMobileAsync(
            string referenceId, CancellationToken cancellationToken)
        {
            try
            {
                SidhCandidate? candidate = await _sidh.GetCandidateByReferenceIdAsync(referenceId, cancellationToken);
                if (candidate is null || string.IsNullOrWhiteSpace(candidate.MobileNumber))
                {
                    return (false, null, false);
                }

                return (true, candidate.MobileNumber, false);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH lookup failed for reference {ReferenceId}.", referenceId);
                return (false, null, true);
            }
        }

        /// <summary>Places (or re-places) a call via the provider and mutates the log in place. Returns success.</summary>
        private async Task<bool> DialAsync(
            Ivrslog log, ResolvedIvrsProvider resolved, string mobileNumber, CancellationToken cancellationToken)
        {
            IvrsProviderResult result = await resolved.Provider.InitiateCallAsync(
                new IvrsProviderCall
                {
                    MobileNumber = mobileNumber,
                    ReferenceId = log.ReferenceId,
                    Token = log.Token,
                },
                resolved.Configuration,
                cancellationToken);

            log.CallId = result.CallId ?? log.CallId;
            log.CallStatus = result.Success ? result.Status : IvrsCallStatus.Failed;
            log.StartedOn = result.Success ? DateTime.UtcNow : log.StartedOn;
            log.EndedOn = null;
            log.DurationSeconds = null;
            log.RecordingUrl = null;
            return result.Success;
        }

        private static IQueryable<Ivrslog> ApplySort(IQueryable<Ivrslog> query, IvrsReportQueryParameters p)
        {
            bool desc = p.SortDescending;
            return (p.SortBy?.Trim().ToLowerInvariant()) switch
            {
                "endedon" => desc ? query.OrderByDescending(i => i.EndedOn) : query.OrderBy(i => i.EndedOn),
                "duration" or "durationseconds" => desc
                    ? query.OrderByDescending(i => i.DurationSeconds)
                    : query.OrderBy(i => i.DurationSeconds),
                "status" or "callstatus" => desc
                    ? query.OrderByDescending(i => i.CallStatus)
                    : query.OrderBy(i => i.CallStatus),
                "campaignid" => desc ? query.OrderByDescending(i => i.CampaignId) : query.OrderBy(i => i.CampaignId),
                "ivrslogid" => desc ? query.OrderByDescending(i => i.IvrslogId) : query.OrderBy(i => i.IvrslogId),
                _ => desc ? query.OrderByDescending(i => i.StartedOn) : query.OrderBy(i => i.StartedOn),
            };
        }

        private static IvrsCallResponse Map(Ivrslog log, string? campaignName) => new()
        {
            IvrsLogId = log.IvrslogId,
            CampaignId = log.CampaignId,
            CampaignName = campaignName,
            ReferenceId = log.ReferenceId,
            CallId = log.CallId,
            CallStatus = log.CallStatus,
            DurationSeconds = log.DurationSeconds,
            RecordingUrl = log.RecordingUrl,
            StartedOn = log.StartedOn,
            EndedOn = log.EndedOn,
        };

        private static List<IvrsTrendPoint> BuildDailySeries(
            Dictionary<DateTime, long> counts, DateTime since, int days)
        {
            var series = new List<IvrsTrendPoint>(days);
            for (int i = 0; i < days; i++)
            {
                DateTime day = since.AddDays(i);
                counts.TryGetValue(day, out long value);
                series.Add(new IvrsTrendPoint { Date = day.ToString("yyyy-MM-dd"), Count = value });
            }

            return series;
        }

        private static double Percent(long part, long total) =>
            total == 0 ? 0 : Math.Round((double)part / total * 100, 1);

        private sealed class DayCount
        {
            public DateTime Day { get; set; }

            public long Count { get; set; }
        }
    }
}
