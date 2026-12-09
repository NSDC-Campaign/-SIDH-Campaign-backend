using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Dashboard;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Produces dashboard analytics with server-side aggregation. Queries are
    /// projection-only (GroupBy/Count translated to SQL), use AsNoTracking, and
    /// never materialise full entity graphs — so each endpoint is a small, fixed
    /// number of round-trips regardless of table size.
    /// </summary>
    public class DashboardService : IDashboardService
    {
        // Rolling window (in days) for every "over time" trend series.
        private const int TrendDays = 30;

        // Forms-by-campaign points sent to the polar charts. The page draws the
        // largest few and sums the rest, and the campaign page needs its own
        // campaign in the list however small, so send them all up to a sane cap.
        private const int MaxCampaignPoints = 500;

        // Status buckets. Comparison is case-insensitive and data-driven, so unknown
        // provider statuses simply fall through to the "pending/other" remainder.
        private static readonly string[] DeliveredStatuses = { "Delivered" };
        private static readonly string[] ReadStatuses = { "Read" };
        private static readonly string[] FailedStatuses = { "Failed", "Error", "Undelivered", "Rejected" };
        private static readonly string[] CallCompleted = { "Completed", "Answered" };
        private static readonly string[] CallFailed = { "Failed", "Error" };
        private static readonly string[] CallMissed = { "Missed", "NoAnswer", "No Answer", "Busy", "Cancelled" };

        private readonly SidhContext _db;
        private readonly ILogger<DashboardService> _logger;

        public DashboardService(SidhContext db, ILogger<DashboardService> logger)
        {
            _db = db;
            _logger = logger;
        }

        public async Task<ServiceResult<DashboardSummaryResponse>> GetSummaryAsync()
        {
            int totalCampaigns = await _db.Campaigns.CountAsync();
            int totalForms = await _db.Forms.CountAsync();
            int totalUsers = await _db.Users.CountAsync();
            long totalRecipients = await _db.CampaignRecipients.LongCountAsync();

            long totalSms = await _db.Smslogs.LongCountAsync();
            long totalWhatsApp = await _db.WhatsAppLogs.LongCountAsync();
            long totalIvrs = await _db.Ivrslogs.LongCountAsync();
            long totalFormResponses = await DistinctFormSubmissionsAsync();

            long deliveredSms = await _db.Smslogs.LongCountAsync(s => s.DeliveryStatus == "Delivered");
            long deliveredWhatsApp = await _db.WhatsAppLogs
                .LongCountAsync(w => w.DeliveryStatus == "Delivered" || w.DeliveryStatus == "Read");
            long deliverableTotal = totalSms + totalWhatsApp;

            List<ChartPoint> campaignsByChannel = await _db.Campaigns.AsNoTracking()
                .GroupBy(c => c.Channel)
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync();

            List<ChartPoint> campaignsByStatus = await _db.Campaigns.AsNoTracking()
                .GroupBy(c => c.Status)
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync();

            var response = new DashboardSummaryResponse
            {
                TotalCampaigns = totalCampaigns,
                TotalForms = totalForms,
                TotalUsers = totalUsers,
                TotalRecipients = totalRecipients,
                TotalSmsSent = totalSms,
                TotalWhatsAppSent = totalWhatsApp,
                TotalIvrsCalls = totalIvrs,
                TotalFormResponses = totalFormResponses,
                OverallDeliveryRate = Percent(deliveredSms + deliveredWhatsApp, deliverableTotal),
                CampaignsByChannel = campaignsByChannel,
                CampaignsByStatus = campaignsByStatus,
                MessagesByChannel = new List<ChartPoint>
                {
                    new() { Label = "SMS", Value = totalSms },
                    new() { Label = "WhatsApp", Value = totalWhatsApp },
                    new() { Label = "IVRS", Value = totalIvrs },
                },
            };

            return ServiceResult<DashboardSummaryResponse>.Ok(response);
        }

        public async Task<ServiceResult<CampaignStatisticsResponse>> GetCampaignStatisticsAsync()
        {
            int total = await _db.Campaigns.CountAsync();

            List<ChartPoint> byStatus = await _db.Campaigns.AsNoTracking()
                .GroupBy(c => c.Status)
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync();

            List<ChartPoint> byChannel = await _db.Campaigns.AsNoTracking()
                .GroupBy(c => c.Channel)
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync();

            DateTime since = TrendStart();
            Dictionary<DateTime, long> perDay = await _db.Campaigns.AsNoTracking()
                .Where(c => c.CreatedDate >= since)
                .GroupBy(c => c.CreatedDate.Date)
                .Select(g => new DayCount { Day = g.Key, Count = (long)g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count);

            var response = new CampaignStatisticsResponse
            {
                TotalCampaigns = total,
                ByStatus = byStatus,
                ByChannel = byChannel,
                CampaignsOverTime = BuildDailySeries(perDay, since, TrendDays),
            };

            return ServiceResult<CampaignStatisticsResponse>.Ok(response);
        }

        public async Task<ServiceResult<SmsStatisticsResponse>> GetSmsStatisticsAsync()
        {
            List<ChartPoint> byStatus = await _db.Smslogs.AsNoTracking()
                .GroupBy(s => s.DeliveryStatus ?? "Unknown")
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync();

            long total = byStatus.Sum(p => p.Value);
            long delivered = SumByLabels(byStatus, DeliveredStatuses);
            long failed = SumByLabels(byStatus, FailedStatuses);
            long pending = Math.Max(0, total - delivered - failed);

            DateTime since = TrendStart();
            Dictionary<DateTime, long> perDay = await _db.Smslogs.AsNoTracking()
                .Where(s => s.SentDate != null && s.SentDate >= since)
                .GroupBy(s => s.SentDate!.Value.Date)
                .Select(g => new DayCount { Day = g.Key, Count = (long)g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count);

            var response = new SmsStatisticsResponse
            {
                TotalSent = total,
                Delivered = delivered,
                Pending = pending,
                Failed = failed,
                DeliveryRate = Percent(delivered, total),
                FailureRate = Percent(failed, total),
                ByStatus = byStatus,
                OverTime = BuildDailySeries(perDay, since, TrendDays),
            };

            return ServiceResult<SmsStatisticsResponse>.Ok(response);
        }

        public async Task<ServiceResult<WhatsAppStatisticsResponse>> GetWhatsAppStatisticsAsync()
        {
            List<ChartPoint> byStatus = await _db.WhatsAppLogs.AsNoTracking()
                .GroupBy(w => w.DeliveryStatus ?? "Unknown")
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync();

            long total = byStatus.Sum(p => p.Value);
            long read = SumByLabels(byStatus, ReadStatuses);
            long deliveredOnly = SumByLabels(byStatus, DeliveredStatuses);
            long failed = SumByLabels(byStatus, FailedStatuses);
            // A read message is also delivered, so delivered includes both buckets.
            long delivered = deliveredOnly + read;
            long pending = Math.Max(0, total - delivered - failed);

            DateTime since = TrendStart();
            Dictionary<DateTime, long> perDay = await _db.WhatsAppLogs.AsNoTracking()
                .Where(w => w.SentDate != null && w.SentDate >= since)
                .GroupBy(w => w.SentDate!.Value.Date)
                .Select(g => new DayCount { Day = g.Key, Count = (long)g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count);

            var response = new WhatsAppStatisticsResponse
            {
                TotalSent = total,
                Delivered = delivered,
                Read = read,
                Pending = pending,
                Failed = failed,
                DeliveryRate = Percent(delivered, total),
                ReadRate = Percent(read, total),
                ByStatus = byStatus,
                OverTime = BuildDailySeries(perDay, since, TrendDays),
            };

            return ServiceResult<WhatsAppStatisticsResponse>.Ok(response);
        }

        public async Task<ServiceResult<IvrsStatisticsResponse>> GetIvrsStatisticsAsync()
        {
            List<ChartPoint> byStatus = await _db.Ivrslogs.AsNoTracking()
                .GroupBy(i => i.CallStatus ?? "Unknown")
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync();

            long total = byStatus.Sum(p => p.Value);
            long completed = SumByLabels(byStatus, CallCompleted);
            long failed = SumByLabels(byStatus, CallFailed);
            long missed = SumByLabels(byStatus, CallMissed);

            long totalDuration = await _db.Ivrslogs
                .Where(i => i.DurationSeconds != null)
                .SumAsync(i => (long)i.DurationSeconds!.Value);
            double? avgDuration = await _db.Ivrslogs
                .Where(i => i.DurationSeconds != null)
                .AverageAsync(i => (double?)i.DurationSeconds!.Value);

            DateTime since = TrendStart();
            Dictionary<DateTime, long> perDay = await _db.Ivrslogs.AsNoTracking()
                .Where(i => i.StartedOn != null && i.StartedOn >= since)
                .GroupBy(i => i.StartedOn!.Value.Date)
                .Select(g => new DayCount { Day = g.Key, Count = (long)g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count);

            var response = new IvrsStatisticsResponse
            {
                TotalCalls = total,
                Completed = completed,
                Failed = failed,
                Missed = missed,
                ConnectRate = Percent(completed, total),
                TotalDurationSeconds = totalDuration,
                AverageDurationSeconds = Math.Round(avgDuration ?? 0, 1),
                ByStatus = byStatus,
                OverTime = BuildDailySeries(perDay, since, TrendDays),
            };

            return ServiceResult<IvrsStatisticsResponse>.Ok(response);
        }

        public async Task<ServiceResult<FormStatisticsResponse>> GetFormStatisticsAsync()
        {
            int totalForms = await _db.Forms.CountAsync();
            int totalFields = await _db.FormFields.CountAsync();
            // Header = one submission; detail = one field value.
            long fieldEntries = await _db.FormResponseDetails.LongCountAsync();
            long distinctSubmissions = await DistinctFormSubmissionsAsync();

            long totalRecipients = await _db.CampaignRecipients.LongCountAsync();
            long submittedRecipients = await RespondedRecipients(_db.CampaignRecipients).LongCountAsync();

            List<ChartPoint> topFields = await _db.FormResponseDetails.AsNoTracking()
                .GroupBy(d => d.FieldName)
                .Select(g => new ChartPoint { Label = g.Key, Value = (long)g.Count() })
                .OrderByDescending(p => p.Value)
                .Take(8)
                .ToListAsync();

            DateTime since = TrendStart();
            Dictionary<DateTime, long> perDay = await _db.FormResponses.AsNoTracking()
                .Where(r => r.SubmittedDate >= since && r.Disposition == ResponseDisposition.Completed)
                .GroupBy(r => r.SubmittedDate.Date)
                .Select(g => new DayCount { Day = g.Key, Count = (long)g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count);

            var response = new FormStatisticsResponse
            {
                TotalForms = totalForms,
                TotalFields = totalFields,
                TotalResponses = distinctSubmissions,
                TotalFieldEntries = fieldEntries,
                SubmissionRate = Percent(submittedRecipients, totalRecipients),
                ResponsesOverTime = BuildDailySeries(perDay, since, TrendDays),
                TopFields = topFields,
            };

            return ServiceResult<FormStatisticsResponse>.Ok(response);
        }

        public async Task<ServiceResult<FormInsightsResponse>> GetFormInsightsAsync(
            int? stateId, int? campaignId = null, CancellationToken cancellationToken = default)
        {
            // Two scopes share the one stateId: responses filter on the state captured
            // at submission; campaign-level charts filter to campaigns targeting it.
            // Insights describe what candidates answered, so interactions that closed
            // before the survey was answered are out of scope entirely.
            IQueryable<FormResponse> responses = _db.FormResponses.AsNoTracking()
                .Where(r => r.Disposition == ResponseDisposition.Completed);
            IQueryable<Campaign> campaigns = _db.Campaigns.AsNoTracking();
            if (stateId is int sid)
            {
                responses = responses.Where(r => r.StateId == sid);
                campaigns = campaigns.Where(c => c.CampaignStates.Any(cs => cs.StateId == sid));
            }

            // The per-campaign comparison chart is built BEFORE the campaign filter is
            // applied, so it always compares across campaigns (state-scoped only).
            List<CampaignChartPoint> byCampaign = await responses
                .GroupBy(r => new { r.CampaignId, r.Campaign.CampaignName })
                .Select(g => new CampaignChartPoint
                {
                    CampaignId = g.Key.CampaignId,
                    Label = g.Key.CampaignName,
                    Value = g.LongCount(),
                })
                .OrderByDescending(p => p.Value)
                .Take(MaxCampaignPoints)
                .ToListAsync(cancellationToken);

            if (campaignId is int cid)
            {
                responses = responses.Where(r => r.CampaignId == cid);
                campaigns = campaigns.Where(c => c.CampaignId == cid);
            }

            DateTime since = TrendStart();
            Dictionary<DateTime, long> perDay = await responses
                .Where(r => r.SubmittedDate >= since)
                .GroupBy(r => r.SubmittedDate.Date)
                .Select(g => new DayCount { Day = g.Key, Count = (long)g.Count() })
                .ToDictionaryAsync(x => x.Day, x => x.Count, cancellationToken);

            List<StateChartPoint> byState = await responses
                .Where(r => r.StateId != null && r.State != null)
                .GroupBy(r => new { r.StateId, r.State!.StateName })
                .Select(g => new StateChartPoint
                {
                    StateId = g.Key.StateId!.Value,
                    Label = g.Key.StateName,
                    Value = g.LongCount(),
                })
                .OrderByDescending(p => p.Value)
                .ToListAsync(cancellationToken);

            List<ChartPoint> byLanguage = await responses
                .GroupBy(r => r.Language ?? "unknown")
                .Select(g => new ChartPoint { Label = g.Key, Value = g.LongCount() })
                .OrderByDescending(p => p.Value)
                .ToListAsync(cancellationToken);

            // Legacy rows (null) predate source capture and are candidate submissions.
            List<ChartPoint> bySource = await responses
                .GroupBy(r => r.SubmittedBy ?? "Candidate")
                .Select(g => new ChartPoint { Label = g.Key, Value = g.LongCount() })
                .OrderByDescending(p => p.Value)
                .ToListAsync(cancellationToken);

            // Device used: candidates' own submissions only. Few distinct summaries, so grouped in SQL, named here.
            var bySummary = await responses
                .Where(r => r.SubmittedBy == null || r.SubmittedBy == "Candidate")
                .GroupBy(r => r.UserAgent)
                .Select(g => new { Summary = g.Key, Count = g.LongCount() })
                .ToListAsync(cancellationToken);
            List<ChartPoint> byDevice = DeviceGroup.Tally(bySummary.Select(x => (x.Summary, x.Count)))
                .Select(x => new ChartPoint { Label = x.Group, Value = x.Count })
                .ToList();

            // Opens follow the campaign-level scope: the campaign, or the campaigns targeting the state.
            // Empty until Scripts/2026-12-09_FormOpens.sql has been run (208 = table not found).
            List<(string Group, long Count)> openRows;
            try
            {
                openRows = (await _db.FormOpens.AsNoTracking()
                    .Where(o => campaigns.Any(c => c.CampaignId == o.CampaignId))
                    .GroupBy(o => o.DeviceGroup)
                    .Select(g => new { Group = g.Key, Count = g.LongCount() })
                    .ToListAsync(cancellationToken))
                    .Select(x => (x.Group, x.Count))
                    .ToList();
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
            {
                openRows = new();
            }

            List<ChartPoint> opensByDevice = DeviceGroup.Order(openRows)
                .Select(x => new ChartPoint { Label = x.Group, Value = x.Count })
                .ToList();

            List<ChartPoint> byStatus = await campaigns
                .GroupBy(c => c.Status)
                .Select(g => new ChartPoint { Label = g.Key, Value = g.LongCount() })
                .OrderByDescending(p => p.Value)
                .ToListAsync(cancellationToken);

            List<CampaignCompletionItem> completion = await campaigns
                .Where(c => c.CampaignRecipients.Count > 0)
                .Select(c => new CampaignCompletionItem
                {
                    CampaignId = c.CampaignId,
                    CampaignName = c.CampaignName,
                    Sent = c.CampaignRecipients.Count,
                    Submitted = c.CampaignRecipients.Count(
                        r => r.FormSubmitted
                             && _db.FormResponses.Any(f => f.CampaignId == r.CampaignId
                                                           && f.ReferenceId == r.ReferenceId
                                                           && f.Disposition == ResponseDisposition.Completed)),
                })
                .OrderByDescending(x => x.Submitted)
                .ThenByDescending(x => x.Sent)
                .Take(10)
                .ToListAsync(cancellationToken);
            foreach (CampaignCompletionItem item in completion)
            {
                item.Rate = Percent(item.Submitted, item.Sent);
            }

            long totalSent = await campaigns
                .SelectMany(c => c.CampaignRecipients)
                .LongCountAsync(cancellationToken);
            long totalSubmitted = await RespondedRecipients(campaigns.SelectMany(c => c.CampaignRecipients))
                .LongCountAsync(cancellationToken);

            List<UploadHealthItem> uploads = await _db.DialerUploads.AsNoTracking()
                .Where(u => stateId == null || u.Campaign.CampaignStates.Any(cs => cs.StateId == stateId))
                .OrderByDescending(u => u.CreatedDate)
                .Take(5)
                .Select(u => new UploadHealthItem
                {
                    UploadId = u.UploadId,
                    CampaignName = u.Campaign.CampaignName,
                    DialerCampaignName = u.DialerCampaignName,
                    Status = u.Status,
                    TotalRows = u.TotalRows,
                    NumbersProcessed = u.NumbersProcessed,
                    NumbersNotProcessed = u.NumbersNotProcessed,
                    CreatedDate = u.CreatedDate,
                })
                .ToListAsync(cancellationToken);

            var insights = new FormInsightsResponse
            {
                StateId = stateId,
                CampaignId = campaignId,
                SubmissionsOverTime = BuildDailySeries(perDay, since, TrendDays),
                ResponsesByState = byState,
                ResponsesByLanguage = byLanguage,
                ResponsesBySource = bySource,
                ResponsesByDevice = byDevice,
                OpensByDevice = opensByDevice,
                ResponsesByCampaign = byCampaign,
                CampaignsByStatus = byStatus,
                CampaignCompletion = completion,
                TotalSent = totalSent,
                TotalSubmitted = totalSubmitted,
                CompletionRate = Percent(totalSubmitted, totalSent),
                RecentUploads = uploads,
            };

            return ServiceResult<FormInsightsResponse>.Ok(insights);
        }

        public async Task<ServiceResult<IReadOnlyList<RecentActivityItem>>> GetRecentActivitiesAsync(int count)
        {
            count = Math.Clamp(count, 1, 100);

            // Left-join to Users without a navigation property via a correlated subquery.
            List<RecentActivityItem> items = await _db.AuditLogs.AsNoTracking()
                .OrderByDescending(a => a.CreatedDate)
                .Take(count)
                .Select(a => new RecentActivityItem
                {
                    AuditId = a.AuditId,
                    UserId = a.UserId,
                    UserName = _db.Users
                        .Where(u => u.UserId == a.UserId)
                        .Select(u => u.UserName)
                        .FirstOrDefault(),
                    Action = a.Action,
                    EntityName = a.EntityName,
                    EntityId = a.EntityId,
                    CreatedDate = a.CreatedDate,
                })
                .ToListAsync();

            return ServiceResult<IReadOnlyList<RecentActivityItem>>.Ok(items);
        }

        public async Task<ServiceResult<IReadOnlyList<TopCampaignItem>>> GetTopCampaignsAsync(int count)
        {
            count = Math.Clamp(count, 1, 50);

            List<TopCampaignItem> items = await _db.Campaigns.AsNoTracking()
                .OrderByDescending(c => c.CampaignRecipients.Count)
                .ThenByDescending(c => c.CreatedDate)
                .Take(count)
                .Select(c => new TopCampaignItem
                {
                    CampaignId = c.CampaignId,
                    CampaignName = c.CampaignName,
                    Channel = c.Channel,
                    Status = c.Status,
                    CreatedDate = c.CreatedDate,
                    RecipientCount = c.CampaignRecipients.Count,
                    SmsCount = c.Smslogs.Count,
                    WhatsAppCount = c.WhatsAppLogs.Count,
                    IvrsCount = c.Ivrslogs.Count,
                    FormResponseCount = c.FormResponses.Count(f => f.Disposition == ResponseDisposition.Completed),
                    DeliveredCount =
                        c.Smslogs.Count(s => s.DeliveryStatus == "Delivered")
                        + c.WhatsAppLogs.Count(w => w.DeliveryStatus == "Delivered" || w.DeliveryStatus == "Read"),
                })
                .ToListAsync();

            return ServiceResult<IReadOnlyList<TopCampaignItem>>.Ok(items);
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>
        /// Each FormResponse header is one submission — but only a COMPLETED one
        /// counts as a response. Interactions closed early (wrong number, training
        /// not confirmed) also write a header, and counting those would report a
        /// wrong number as a respondent. See Helpers/ResponseDisposition.cs.
        /// </summary>
        private Task<long> DistinctFormSubmissionsAsync() =>
            _db.FormResponses.AsNoTracking()
                .LongCountAsync(f => f.Disposition == ResponseDisposition.Completed);

        /// <summary>
        /// Recipients who answered the survey in full. FormSubmitted alone means
        /// "interaction closed", which is also true of a wrong number.
        /// </summary>
        private IQueryable<CampaignRecipient> RespondedRecipients(IQueryable<CampaignRecipient> source) =>
            source.Where(r => r.FormSubmitted
                              && _db.FormResponses.Any(f => f.CampaignId == r.CampaignId
                                                            && f.ReferenceId == r.ReferenceId
                                                            && f.Disposition == ResponseDisposition.Completed));

        private static DateTime TrendStart() => DateTime.UtcNow.Date.AddDays(-(TrendDays - 1));

        private static double Percent(long part, long total) =>
            total == 0 ? 0 : Math.Round((double)part / total * 100, 1);

        private static long SumByLabels(IEnumerable<ChartPoint> points, string[] labels) =>
            points.Where(p => labels.Contains(p.Label, StringComparer.OrdinalIgnoreCase)).Sum(p => p.Value);

        /// <summary>Expands a sparse date→count map into a continuous, zero-filled daily series.</summary>
        private static List<ChartPoint> BuildDailySeries(
            Dictionary<DateTime, long> counts, DateTime since, int days)
        {
            var series = new List<ChartPoint>(days);
            for (int i = 0; i < days; i++)
            {
                DateTime day = since.AddDays(i);
                counts.TryGetValue(day, out long value);
                series.Add(new ChartPoint { Label = day.ToString("yyyy-MM-dd"), Value = value });
            }

            return series;
        }

        /// <summary>Projection shape for date-bucketed aggregates.</summary>
        private sealed class DayCount
        {
            public DateTime Day { get; set; }

            public long Count { get; set; }
        }
    }
}
