using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Analytics;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using static SIDH_Api.Helpers.AnalyticsRules;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Builds the analytics dashboard. See <see cref="AnalyticsRules"/> for what each number means.
    ///
    /// States: a person's state is their campaign's target state. People in a campaign aimed at several states (or at
    /// none) are counted under "Several states" rather than guessed: a recipient's own state is not stored yet. With a
    /// state filter, people and communications come from the campaigns aimed only at a chosen state; the campaign count
    /// includes every campaign aimed at a chosen state.
    ///
    /// Two kinds of work, chosen for speed at lakhs of recipients:
    ///  - People: one set-based query works out, per recipient, whether they were contacted, reached and responded, and
    ///    puts people with the same history (same campaigns, same outcome in each) into one group. Only the groups and
    ///    their sizes come back, never a row per person.
    ///  - Communications: one set-based query counts messages and calls by channel, status, day and hour; only the
    ///    groups come back.
    /// </summary>
    public class AnalyticsService : IAnalyticsService
    {
        public const int TopCampaignCount = 10;
        public const int TopAgentCount = 15;
        public const int MaxCampaignOptions = 500;
        public const string StateNotSplit = "Several states (not split)";

        /// <summary>The per-state key for people in campaigns aimed at several states, or none. Real state ids start at 1.</summary>
        private const int NoState = 0;

        /// <summary>
        /// Seconds one query of this page may take. After a restart or an idle time the database reads everything from
        /// disk, and the default of 30 then ended the first load with an error.
        /// </summary>
        private const int QueryTimeoutSeconds = 60;

        private readonly SidhContext _db;
        private readonly ICampaignSkipService? _skips;
        private readonly ILogger<AnalyticsService>? _logger;

        public AnalyticsService(SidhContext db, ICampaignSkipService? skips = null, ILogger<AnalyticsService>? logger = null)
        {
            _db = db;
            _skips = skips;
            _logger = logger;
        }

        /// <summary>
        /// What happened in one campaign to a group of people with the same history. A group in several campaigns has one
        /// fact per campaign with the same <paramref name="Group"/> number, so its people are counted once.
        /// </summary>
        private sealed record Fact(int CampaignId, int Group, long People, string CampaignChannel, int StateId, bool Responded, bool Initiated, bool Reached);

        /// <summary>Communications grouped by channel, status and (optionally) Indian day and hour.</summary>
        private sealed class AttemptBucket
        {
            public string Channel { get; set; } = string.Empty;
            public string? Status { get; set; }
            public DateTime? Day { get; set; }
            public int? Hour { get; set; }
            public long Count { get; set; }
        }

        private sealed record CampaignInfo(int Id, string Name, string Channel, string Status, DateTime Created, List<int> StateIds);

        private sealed record Unique(long Targeted, long Responded);

        public async Task<ServiceResult<AnalyticsDashboardResponse>> GetDashboardAsync(Filter filter, CancellationToken cancellationToken = default)
        {
            _db.Database.SetCommandTimeout(QueryTimeoutSeconds);

            var response = new AnalyticsDashboardResponse
            {
                From = filter.From?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                To = filter.To?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            };

            List<CampaignInfo> campaigns = await LoadCampaignsAsync(filter, filter.From, filter.To, cancellationToken);
            List<CampaignInfo> viewed = InView(campaigns, filter.StateIds);
            List<CampaignInfo> counted = PeopleFrom(viewed, filter.StateIds);
            List<int> ids = counted.Select(c => c.Id).ToList();
            List<Fact> facts = await LoadFactsAsync(counted, cancellationToken);
            List<AttemptBucket> buckets = await LoadAttemptsAsync(counted, cancellationToken);

            // ---- people
            Unique all = Count(facts);
            response.Kpis = BuildKpis(viewed.Count, all, buckets);
            response.Funnel = new List<AnalyticsStage>
            {
                new() { Key = "targeted", Label = "Targeted", Value = all.Targeted },
                new() { Key = "initiated", Label = "Contact initiated", Value = Distinct(facts.Where(f => f.Initiated)) },
                new() { Key = "reached", Label = "Delivered / connected", Value = Distinct(facts.Where(f => f.Reached)) },
                new() { Key = "responded", Label = "Responded", Value = all.Responded },
            };

            Dictionary<int, Unique> perCampaign = facts.GroupBy(f => f.CampaignId).ToDictionary(g => g.Key, g => Count(g));
            Dictionary<string, Unique> perChannel = facts.GroupBy(f => ChannelOf(f.CampaignChannel)).ToDictionary(g => g.Key, g => Count(g));
            Dictionary<int, Unique> perState = facts.GroupBy(f => f.StateId).ToDictionary(g => g.Key, g => Count(g));
            Dictionary<int, List<AnalyticsStateChannel>> perStateChannel = facts
                .GroupBy(f => f.StateId)
                .ToDictionary(g => g.Key, g => g
                    .GroupBy(f => ChannelOf(f.CampaignChannel))
                    .Select(c => (Key: c.Key, People: Count(c)))
                    .OrderBy(c => ChannelOrder(c.Key))
                    .Select(c => new AnalyticsStateChannel
                    {
                        Channel = c.Key,
                        Label = LabelOf(c.Key),
                        Targeted = c.People.Targeted,
                        Responded = c.People.Responded,
                        ResponseRate = Rate(c.People.Responded, c.People.Targeted),
                    })
                    .ToList());

            response.TopCampaigns = viewed
                .Select(c =>
                {
                    Unique n = perCampaign.GetValueOrDefault(c.Id) ?? new Unique(0, 0);
                    return new AnalyticsCampaignRow
                    {
                        CampaignId = c.Id,
                        CampaignName = c.Name,
                        Channel = LabelOf(ChannelOf(c.Channel)),
                        Status = c.Status,
                        Targeted = n.Targeted,
                        Responded = n.Responded,
                        ResponseRate = Rate(n.Responded, n.Targeted),
                    };
                })
                .Where(r => r.Targeted > 0)
                .OrderByDescending(r => r.ResponseRate).ThenByDescending(r => r.Responded).ThenBy(r => r.CampaignName)
                .Take(TopCampaignCount)
                .ToList();

            response.CampaignStatuses = viewed
                .GroupBy(c => c.Status)
                .Select(g => new AnalyticsNamedCount { Label = g.Key, Value = g.Count() })
                .OrderByDescending(s => s.Value)
                .ToList();

            response.Channels = BuildChannels(viewed, perChannel, buckets);
            response.States = await BuildStatesAsync(viewed, perState, perStateChannel, filter.StateIds, cancellationToken);
            response.DeliveryFunnels = BuildDeliveryFunnels(response.Channels, buckets, facts);

            // ---- over time
            response.Timeline = await BuildTimelineAsync(viewed, perCampaign, buckets, ids, cancellationToken);
            response.Heatmap = buckets
                .Where(b => b.Day is not null && b.Hour is not null)
                .GroupBy(b => (Day: WeekdayIndex(b.Day!.Value), Hour: b.Hour!.Value))
                .Select(g => new AnalyticsHeatCell { Day = g.Key.Day, Hour = g.Key.Hour, Value = g.Sum(b => b.Count) })
                .OrderBy(c => c.Day).ThenBy(c => c.Hour)
                .ToList();

            // ---- calls
            List<AttemptBucket> calls = buckets.Where(b => IsCallChannel(b.Channel)).ToList();
            response.CallOutcomes = CallOutcomes
                .Select(o => new AnalyticsNamedCount { Label = o, Value = calls.Where(b => CallOutcomeOf(b.Status) == o).Sum(b => b.Count) })
                .Where(o => o.Value > 0)
                .ToList();

            if (viewed.Any(c => ChannelOf(c.Channel) == AgentCalling))
            {
                List<Fact> agentFacts = facts.Where(f => ChannelOf(f.CampaignChannel) == AgentCalling).ToList();
                List<AttemptBucket> agentCalls = buckets.Where(b => b.Channel == AgentCalling).ToList();
                response.AgentCalling = new AnalyticsAgentCalling
                {
                    TotalCalls = agentCalls.Sum(b => b.Count),
                    Connected = agentCalls.Where(b => IvrsCallStatus.IsCompleted(b.Status)).Sum(b => b.Count),
                    Successful = Distinct(agentFacts.Where(f => f.Responded)),
                    Pending = Distinct(agentFacts.Where(f => f.Initiated && !f.Reached && !f.Responded)),
                };
            }

            response.Agents = await BuildAgentsAsync(ids, cancellationToken);

            // ---- candidates the campaigns in view meant to contact but did not (SMS and the dialer), by reason
            if (_skips is not null)
            {
                try
                {
                    CampaignSkipSummary skipped = await _skips.CountByReasonAsync(
                        viewed.Select(c => c.Id).ToList(), filter.StateIds, cancellationToken);
                    response.Skipped = skipped.Reasons
                        .Select(r => new AnalyticsNamedCount { Label = r.Label, Value = r.Count })
                        .ToList();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // The rest of the page still loads (e.g. before Scripts/2026-12-16_CampaignSkips.sql has run).
                    _logger?.LogWarning(ex, "Could not count skipped candidates for the analytics page.");
                }
            }

            // ---- the previous window of the same length, for the change figures
            if (filter.From is { } from && filter.To is { } to)
            {
                (DateOnly prevFrom, DateOnly prevTo) = PreviousWindow(from, to);
                response.PreviousFrom = prevFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                response.PreviousTo = prevTo.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                response.PreviousKpis = await LoadKpisAsync(filter, prevFrom, prevTo, cancellationToken);
            }

            // ---- filter choices
            response.StateOptions = await _db.States.AsNoTracking()
                .Where(s => s.IsActive)
                .OrderBy(s => s.StateName)
                .Select(s => new AnalyticsOption { Id = s.StateId, Name = s.StateName })
                .ToListAsync(cancellationToken);
            response.CampaignOptions = (await _db.Campaigns.AsNoTracking()
                    .OrderByDescending(c => c.CreatedDate)
                    .Take(MaxCampaignOptions)
                    .Select(c => new { c.CampaignId, c.CampaignName, c.Channel })
                    .ToListAsync(cancellationToken))
                .Select(c => new AnalyticsCampaignOption { Id = c.CampaignId, Name = c.CampaignName, Channel = LabelOf(ChannelOf(c.Channel)) })
                .ToList();

            return ServiceResult<AnalyticsDashboardResponse>.Ok(response);
        }

        // ------------------------------------------------------------------ campaigns and people

        private async Task<List<CampaignInfo>> LoadCampaignsAsync(Filter filter, DateOnly? from, DateOnly? to, CancellationToken cancellationToken)
        {
            IQueryable<Campaign> query = _db.Campaigns.AsNoTracking();

            if (from is { } f)
            {
                DateTime start = UtcStartOf(f);
                query = query.Where(c => c.CreatedDate >= start);
            }

            if (to is { } t)
            {
                DateTime end = UtcStartOf(t.AddDays(1));
                query = query.Where(c => c.CreatedDate < end);
            }

            if (filter.CampaignId is { } campaignId)
            {
                query = query.Where(c => c.CampaignId == campaignId);
            }

            if (filter.Channels.Count > 0)
            {
                IReadOnlyList<string> stored = CampaignChannelsFor(filter.Channels);
                query = query.Where(c => stored.Contains(c.Channel));
            }

            // The state filter is applied afterwards (InView, PeopleFrom): it needs each campaign's target states.
            var rows = await query
                .Select(c => new
                {
                    c.CampaignId,
                    c.CampaignName,
                    c.Channel,
                    c.Status,
                    c.CreatedDate,
                    States = c.CampaignStates.Select(s => s.StateId).ToList(),
                })
                .ToListAsync(cancellationToken);

            return rows.Select(r => new CampaignInfo(r.CampaignId, r.CampaignName, r.Channel, r.Status, r.CreatedDate, r.States)).ToList();
        }

        /// <summary>Campaigns in view: with a state filter, those aimed at a chosen state.</summary>
        private static List<CampaignInfo> InView(List<CampaignInfo> campaigns, IReadOnlyList<int> stateIds) =>
            stateIds.Count == 0 ? campaigns : campaigns.Where(c => c.StateIds.Any(stateIds.Contains)).ToList();

        /// <summary>
        /// The campaigns whose people and communications are counted. With a state filter, only campaigns aimed at one
        /// state (a chosen one): a campaign aimed at several states cannot be split by state yet.
        /// </summary>
        private static List<CampaignInfo> PeopleFrom(List<CampaignInfo> viewed, IReadOnlyList<int> stateIds) =>
            stateIds.Count == 0 ? viewed : viewed.Where(c => c.StateIds.Count == 1).ToList();

        /// <summary>A person's state: their campaign's, when it is aimed at exactly one state.</summary>
        private static int StateOf(CampaignInfo campaign) => campaign.StateIds.Count == 1 ? campaign.StateIds[0] : NoState;

        private static long Distinct(IEnumerable<Fact> facts)
        {
            var seen = new HashSet<int>();
            long people = 0;
            foreach (Fact f in facts)
            {
                if (seen.Add(f.Group)) people += f.People;
            }

            return people;
        }

        private static Unique Count(IEnumerable<Fact> facts)
        {
            var targeted = new HashSet<int>();
            var responded = new HashSet<int>();
            long targetedPeople = 0;
            long respondedPeople = 0;
            foreach (Fact f in facts)
            {
                if (targeted.Add(f.Group)) targetedPeople += f.People;
                if (f.Responded && responded.Add(f.Group)) respondedPeople += f.People;
            }

            return new Unique(targetedPeople, respondedPeople);
        }

        // ------------------------------------------------------------------ the two heavy reads

        // The two heavy reads are written as set-based SQL. Measured at two lakh recipients on LocalDB:
        //  - checking each recipient with sub-queries (what LINQ produced) passed the 30-second limit;
        //  - grouping each table and LEFT JOINing the groups took 36 to 104 seconds, because the database cannot tell
        //    how many campaign ids the JSON holds, guesses a few and picks plans for a few;
        //  - stacking the tables (UNION ALL) and grouping once by campaign and reference ID takes under a second, and
        //    has no joins for a bad guess to spoil.
        // Both queries RECOMPILE: a plan cached while the tables were small was reused after they grew and took over 45
        // seconds; compiling each time costs milliseconds and always fits the data. MAX_GRANT_PERCENT = 10: a report must
        // not take the memory the rest of the app needs; when memory was short the uncapped query queued for its grant
        // past every time-out, while capped it ran in under two seconds (spilling to disk when it must). Campaign ids
        // travel as one JSON parameter; statuses are our own constants written into the text as literals.
        //
        // The people query, measured at 19 lakh recipient rows on one core with 1 GB for the database (processor time):
        //  - stacking all the tables and returning a row per recipient: 7.8 s, and 382 MB read;
        //  - the same with a text per person (STRING_AGG): 20.5 s, which took over a minute on the live database;
        //  - as now, 2 to 5 s for 4 to 100 campaigns: recipients come from a narrow index, everything else is only looked
        //    up for the few people it changes, and a person's campaigns are packed into numbers, which group cheaply.

        /// <summary>Campaign ids as a table: <c>ids(CampaignId)</c>.</summary>
        private const string IdsCte = "ids AS (SELECT CAST([value] AS INT) AS CampaignId FROM OPENJSON(@ids))";

        private static SqlParameter IdsParameter(IEnumerable<int> ids) =>
            new("@ids", SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(ids) };

        /// <summary>People with the same history, as the SQL returns them (see <see cref="AnalyticsRules.UnpackHistory"/>).</summary>
        private sealed class HistoryRow
        {
            /// <summary>The recipient rows behind one person: one per campaign.</summary>
            public int Entries { get; set; }
            public string Packed { get; set; } = string.Empty;
            public long People { get; set; }
        }

        /// <summary>Every recipient of the campaigns, with their state (see <see cref="StateOf"/>) and what happened to them.</summary>
        private async Task<List<Fact>> LoadFactsAsync(List<CampaignInfo> campaigns, CancellationToken cancellationToken)
        {
            if (campaigns.Count == 0)
            {
                return new List<Fact>();
            }

            List<int> ids = campaigns.Select(c => c.Id).ToList();
            List<Fact>? facts = ToFacts(await LoadHistoriesAsync(ids, onePerPerson: false, cancellationToken), campaigns);

            // A campaign that lists someone twice cannot be unpacked: read again with such rows merged first (slower).
            return facts
                ?? ToFacts(await LoadHistoriesAsync(ids, onePerPerson: true, cancellationToken), campaigns)
                ?? throw new InvalidOperationException("The analytics people query returned a history that cannot be read.");
        }

        /// <summary>One fact per group and campaign; null when a history cannot be unpacked.</summary>
        private static List<Fact>? ToFacts(List<HistoryRow> rows, List<CampaignInfo> campaigns)
        {
            var facts = new List<Fact>();
            for (int group = 0; group < rows.Count; group++)
            {
                HistoryRow row = rows[group];
                if (UnpackHistory(row.Packed, campaigns.Count, row.Entries) is not { } history)
                {
                    return null;
                }

                foreach (HistoryEntry h in history)
                {
                    CampaignInfo c = campaigns[h.CampaignIndex];
                    facts.Add(new Fact(c.Id, group, row.People, c.Channel, StateOf(c), h.Responded, h.Initiated, h.Reached));
                }
            }

            return facts;
        }

        private async Task<List<HistoryRow>> LoadHistoriesAsync(List<int> ids, bool onePerPerson, CancellationToken cancellationToken)
        {
            // c: each campaign's place in the packed numbers (which number, and its weight in it). Whole numbers of ours
            // only, written as literals so the database knows exactly how many campaigns there are.
            string places = string.Join(", ", ids.Select((id, i) => string.Create(CultureInfo.InvariantCulture,
                $"({id}, {i / CampaignsPerNumber}, CAST({1L << (BitsPerCampaign * (i % CampaignsPerNumber))} AS BIGINT))")));
            int numbers = (ids.Count + CampaignsPerNumber - 1) / CampaignsPerNumber;
            string sums = string.Join(", ", Enumerable.Range(0, numbers)
                .Select(n => numbers == 1 ? "SUM(Flags * Weight) AS N0" : $"SUM(CASE WHEN Number = {n} THEN Flags * Weight ELSE 0 END) AS N{n}"));
            string columns = string.Join(", ", Enumerable.Range(0, numbers).Select(n => $"N{n}"));
            string packed = string.Join(", N',', ", Enumerable.Range(0, numbers).Select(n => $"N{n}"));
            string recipients = onePerPerson
                ? "(SELECT CampaignId, ReferenceId, MAX(SentDate) AS SentDate FROM dbo.CampaignRecipients WHERE CampaignId IN (SELECT CampaignId FROM c) GROUP BY CampaignId, ReferenceId)"
                : "dbo.CampaignRecipients";

            // extra: what the recipients index does not say. A person's own row carries the sent mark of every message
            // (it is stamped together with the log), so ordinary "Sent" rows of the big SMS log are not read at all.
            string sql = $"""
                WITH c AS (SELECT CampaignId, Number, Weight FROM (VALUES {places}) AS v (CampaignId, Number, Weight)),
                withoutLogs AS (
                    SELECT CampaignId FROM c
                    WHERE NOT EXISTS (SELECT 1 FROM dbo.SMSLogs AS s WHERE s.CampaignId = c.CampaignId)
                      AND NOT EXISTS (SELECT 1 FROM dbo.WhatsAppLogs AS w WHERE w.CampaignId = c.CampaignId)
                ),
                ev AS (
                    SELECT CampaignId, ReferenceId, 1 AS Responded, 0 AS Init, 0 AS Reached
                    FROM dbo.FormResponses
                    WHERE CampaignId IN (SELECT CampaignId FROM c) AND (Disposition IS NULL OR Disposition = N'{ResponseDisposition.Completed}')
                    UNION ALL
                    SELECT CampaignId, ReferenceId, 0, 1, 0
                    FROM dbo.CampaignRecipients
                    WHERE CampaignId IN (SELECT CampaignId FROM c) AND SentDate IS NULL AND DeliveryStatus <> N'{SmsStatus.Pending}'
                    UNION ALL
                    SELECT CampaignId, ReferenceId, 0, 0, 1
                    FROM dbo.CampaignRecipients
                    WHERE CampaignId IN (SELECT CampaignId FROM withoutLogs) AND DeliveredDate IS NOT NULL
                    UNION ALL
                    SELECT CampaignId, ReferenceId, 0, 1, CASE WHEN DeliveryStatus = N'{SmsStatus.Delivered}' THEN 1 ELSE 0 END
                    FROM dbo.SMSLogs
                    WHERE CampaignId IN (SELECT CampaignId FROM c) AND DeliveryStatus NOT IN (N'{SmsStatus.Sent}', N'{SmsStatus.Pending}')
                    UNION ALL
                    SELECT CampaignId, ReferenceId, 0,
                           CASE WHEN SentDate IS NOT NULL OR (DeliveryStatus IS NOT NULL AND DeliveryStatus <> N'{WhatsAppStatus.Pending}') THEN 1 ELSE 0 END,
                           CASE WHEN DeliveryStatus IN (N'{WhatsAppStatus.Delivered}', N'{WhatsAppStatus.Read}') THEN 1 ELSE 0 END
                    FROM dbo.WhatsAppLogs WHERE CampaignId IN (SELECT CampaignId FROM c)
                    UNION ALL
                    SELECT CampaignId, ReferenceId, 0,
                           CASE WHEN StartedOn IS NOT NULL OR EndedOn IS NOT NULL OR (CallStatus IS NOT NULL AND CallStatus <> N'{IvrsCallStatus.Pending}') THEN 1 ELSE 0 END,
                           CASE WHEN CallStatus IN (N'{IvrsCallStatus.Completed}', N'Answered') THEN 1 ELSE 0 END
                    FROM dbo.IVRSLogs WHERE CampaignId IN (SELECT CampaignId FROM c)
                    UNION ALL
                    SELECT CampaignId, ReferenceId, 0, 1,
                           CASE WHEN Answered = 1 OR CallStatus IN (N'{IvrsCallStatus.Completed}', N'Answered') THEN 1 ELSE 0 END
                    FROM dbo.DialerCalls WHERE CampaignId IN (SELECT CampaignId FROM c)
                ),
                extra AS (
                    SELECT CampaignId, ReferenceId, MAX(Responded) AS Responded, MAX(Init) AS Init, MAX(Reached) AS Reached
                    FROM ev
                    GROUP BY CampaignId, ReferenceId
                ),
                facts AS (
                    SELECT r.ReferenceId, c.Number, c.Weight,
                           {PresentFlag}
                           + CASE WHEN x.Responded = 1 THEN {RespondedFlag} ELSE 0 END
                           + CASE WHEN r.SentDate IS NOT NULL OR x.Init = 1 THEN {InitiatedFlag} ELSE 0 END
                           + CASE WHEN x.Reached = 1 THEN {ReachedFlag} ELSE 0 END AS Flags
                    FROM {recipients} AS r
                    JOIN c ON c.CampaignId = r.CampaignId
                    LEFT JOIN extra AS x ON x.CampaignId = r.CampaignId AND x.ReferenceId = r.ReferenceId
                ),
                people AS (SELECT COUNT(*) AS Entries, {sums} FROM facts GROUP BY ReferenceId),
                histories AS (SELECT Entries, {columns}, COUNT_BIG(*) AS People FROM people GROUP BY Entries, {columns})
                SELECT Entries, CONCAT({packed}, N'') AS Packed, People
                FROM histories
                OPTION (RECOMPILE, MAX_GRANT_PERCENT = 10)
                """;

            return await _db.Database.SqlQueryRaw<HistoryRow>(sql).ToListAsync(cancellationToken);
        }

        /// <summary>Messages and calls as the SQL returns them, grouped.</summary>
        private sealed class AttemptRow
        {
            public string Source { get; set; } = string.Empty;
            public string Channel { get; set; } = string.Empty;
            public string? Status { get; set; }
            public DateTime? Day { get; set; }
            public int? Hour { get; set; }
            public long Count { get; set; }
        }

        /// <summary>
        /// Every message and call that was actually sent or dialled, grouped by channel, status and Indian day and hour.
        /// In a message campaign a provider ran from its own portal (no message rows of ours at all), each recipient counts
        /// once, from their own sent/delivered record. Candidates handed to a dialer are not calls; they appear as the
        /// "sent to dialer" step instead.
        /// </summary>
        private async Task<List<AttemptBucket>> LoadAttemptsAsync(List<CampaignInfo> campaigns, CancellationToken cancellationToken)
        {
            if (campaigns.Count == 0)
            {
                return new List<AttemptBucket>();
            }

            string sql = $"""
                WITH {IdsCte},
                attempts AS (
                    -- In two parts, so the many sent rows come from a narrow index that has no delivered date.
                    SELECT N'SMS' AS Source, c.Channel, l.DeliveryStatus AS Status, l.SentDate AS [When]
                    FROM dbo.SMSLogs AS l JOIN dbo.Campaigns AS c ON c.CampaignId = l.CampaignId
                    WHERE l.CampaignId IN (SELECT CampaignId FROM ids) AND l.SentDate IS NOT NULL
                    UNION ALL
                    SELECT N'SMS', c.Channel, l.DeliveryStatus, l.DeliveredDate
                    FROM dbo.SMSLogs AS l JOIN dbo.Campaigns AS c ON c.CampaignId = l.CampaignId
                    WHERE l.CampaignId IN (SELECT CampaignId FROM ids) AND l.SentDate IS NULL AND l.DeliveryStatus <> N'{SmsStatus.Pending}'
                    UNION ALL
                    SELECT N'WhatsApp', c.Channel, l.DeliveryStatus, COALESCE(l.SentDate, l.DeliveredDate, l.ReadDate)
                    FROM dbo.WhatsAppLogs AS l JOIN dbo.Campaigns AS c ON c.CampaignId = l.CampaignId
                    WHERE l.CampaignId IN (SELECT CampaignId FROM ids)
                      AND (l.SentDate IS NOT NULL OR (l.DeliveryStatus IS NOT NULL AND l.DeliveryStatus <> N'{WhatsAppStatus.Pending}'))
                    UNION ALL
                    SELECT N'Call', c.Channel, l.CallStatus, COALESCE(l.StartedOn, l.EndedOn)
                    FROM dbo.IVRSLogs AS l JOIN dbo.Campaigns AS c ON c.CampaignId = l.CampaignId
                    WHERE l.CampaignId IN (SELECT CampaignId FROM ids)
                      AND (l.StartedOn IS NOT NULL OR l.EndedOn IS NOT NULL OR (l.CallStatus IS NOT NULL AND l.CallStatus <> N'{IvrsCallStatus.Pending}'))
                    UNION ALL
                    -- Agents' calls from the dialer: every row is a call that was dialled (the dialer reported it).
                    SELECT N'Call', c.Channel,
                           CASE WHEN l.Answered = 1 THEN N'{IvrsCallStatus.Completed}' ELSE l.CallStatus END,
                           COALESCE(l.StartedOn, l.EndedOn, l.CreatedDate)
                    FROM dbo.DialerCalls AS l JOIN dbo.Campaigns AS c ON c.CampaignId = l.CampaignId
                    WHERE l.CampaignId IN (SELECT CampaignId FROM ids)
                    UNION ALL
                    SELECT N'Recipient', c.Channel,
                           CASE WHEN r.DeliveredDate IS NOT NULL THEN N'{SmsStatus.Delivered}' ELSE r.DeliveryStatus END,
                           COALESCE(r.SentDate, r.DeliveredDate)
                    FROM dbo.CampaignRecipients AS r JOIN dbo.Campaigns AS c ON c.CampaignId = r.CampaignId
                    WHERE r.CampaignId IN (SELECT CampaignId FROM ids)
                      AND c.Channel NOT IN (N'{CampaignChannel.AgentAssisted}', N'{CampaignChannel.Ivrs}')
                      AND (r.SentDate IS NOT NULL OR (r.DeliveryStatus IS NOT NULL AND r.DeliveryStatus <> N'{SmsStatus.Pending}'))
                      -- Asked per campaign, not per recipient: campaigns with logs are then not read here at all.
                      AND r.CampaignId IN (
                          SELECT i.CampaignId FROM ids AS i
                          WHERE NOT EXISTS (SELECT 1 FROM dbo.SMSLogs AS s WHERE s.CampaignId = i.CampaignId)
                            AND NOT EXISTS (SELECT 1 FROM dbo.WhatsAppLogs AS w WHERE w.CampaignId = i.CampaignId))
                ),
                stamped AS (SELECT Source, Channel, Status, DATEADD(MINUTE, {IstOffsetMinutes}, [When]) AS LocalWhen FROM attempts)
                SELECT Source, Channel, Status, CAST(LocalWhen AS DATE) AS Day, DATEPART(HOUR, LocalWhen) AS Hour, COUNT_BIG(*) AS Count
                FROM stamped
                GROUP BY Source, Channel, Status, CAST(LocalWhen AS DATE), DATEPART(HOUR, LocalWhen)
                OPTION (RECOMPILE, MAX_GRANT_PERCENT = 10)
                """;

            List<AttemptRow> rows = await _db.Database
                .SqlQueryRaw<AttemptRow>(sql, IdsParameter(campaigns.Select(c => c.Id)))
                .ToListAsync(cancellationToken);

            return rows.Select(r => new AttemptBucket
            {
                // Messages keep the channel they were sent on; calls and portal-sent recipients take their campaign's.
                Channel = r.Source switch
                {
                    "SMS" => Sms,
                    "WhatsApp" => WhatsApp,
                    "Call" => ChannelOf(r.Channel) is var k && IsCallChannel(k) ? k : Ivr,
                    _ => ChannelOf(r.Channel),
                },
                Status = r.Status,
                Day = r.Day,
                Hour = r.Hour,
                Count = r.Count,
            }).ToList();
        }

        // ------------------------------------------------------------------ shaping

        private static AnalyticsKpis BuildKpis(int campaigns, Unique people, List<AttemptBucket> buckets) => new()
        {
            Campaigns = campaigns,
            Targeted = people.Targeted,
            Initiated = buckets.Sum(b => b.Count),
            Delivered = buckets.Where(b => OutcomeOf(b.Channel, b.Status) == Delivered).Sum(b => b.Count),
            Failed = buckets.Where(b => OutcomeOf(b.Channel, b.Status) == Failed).Sum(b => b.Count),
            Responded = people.Responded,
            NonResponded = NonResponded(people.Targeted, people.Responded),
            ResponseRate = Rate(people.Responded, people.Targeted),
        };

        private async Task<AnalyticsKpis> LoadKpisAsync(Filter filter, DateOnly from, DateOnly to, CancellationToken cancellationToken)
        {
            List<CampaignInfo> viewed = InView(await LoadCampaignsAsync(filter, from, to, cancellationToken), filter.StateIds);
            List<CampaignInfo> counted = PeopleFrom(viewed, filter.StateIds);
            List<Fact> facts = await LoadFactsAsync(counted, cancellationToken);
            List<AttemptBucket> buckets = await LoadAttemptsAsync(counted, cancellationToken);
            return BuildKpis(viewed.Count, Count(facts), buckets);
        }

        private static List<AnalyticsChannelRow> BuildChannels(List<CampaignInfo> viewed, Dictionary<string, Unique> perChannel, List<AttemptBucket> buckets)
        {
            List<string> keys = viewed.Select(c => ChannelOf(c.Channel))
                .Concat(buckets.Select(b => b.Channel))
                .Distinct()
                .OrderBy(ChannelOrder)
                .ToList();

            return keys.Select(key =>
            {
                Unique people = perChannel.GetValueOrDefault(key) ?? new Unique(0, 0);
                List<AttemptBucket> own = buckets.Where(b => b.Channel == key).ToList();
                return new AnalyticsChannelRow
                {
                    Channel = key,
                    Label = LabelOf(key),
                    Campaigns = viewed.Count(c => ChannelOf(c.Channel) == key),
                    Initiated = own.Sum(b => b.Count),
                    Delivered = own.Where(b => OutcomeOf(key, b.Status) == Delivered).Sum(b => b.Count),
                    Failed = own.Where(b => OutcomeOf(key, b.Status) == Failed).Sum(b => b.Count),
                    Pending = own.Where(b => OutcomeOf(key, b.Status) == Pending).Sum(b => b.Count),
                    Targeted = people.Targeted,
                    Responded = people.Responded,
                    NonResponded = NonResponded(people.Targeted, people.Responded),
                    ResponseRate = Rate(people.Responded, people.Targeted),
                };
            }).ToList();
        }

        /// <summary>The fixed channel order (WhatsApp, SMS, IVR, agent calls …); anything unknown goes last.</summary>
        private static int ChannelOrder(string key) => Array.IndexOf(ChannelKeys, key) is var i && i < 0 ? 99 : i;

        private async Task<List<AnalyticsStateRow>> BuildStatesAsync(
            List<CampaignInfo> viewed, Dictionary<int, Unique> perState, Dictionary<int, List<AnalyticsStateChannel>> perStateChannel,
            IReadOnlyList<int> stateIds, CancellationToken cancellationToken)
        {
            var campaignCounts = new Dictionary<int, int>();
            foreach (CampaignInfo c in viewed)
            {
                foreach (int s in c.StateIds.Where(s => stateIds.Count == 0 || stateIds.Contains(s)))
                {
                    campaignCounts[s] = campaignCounts.GetValueOrDefault(s) + 1;
                }
            }

            List<int> stateKeys = perState.Keys.Where(k => k != NoState).Concat(campaignCounts.Keys).Distinct().ToList();
            Dictionary<int, string> names = await _db.States.AsNoTracking()
                .Where(s => stateKeys.Contains(s.StateId))
                .ToDictionaryAsync(s => s.StateId, s => s.StateName, cancellationToken);

            List<AnalyticsStateRow> rows = stateKeys
                .Select(id => StateRow(id, names.GetValueOrDefault(id, $"State {id}"), campaignCounts.GetValueOrDefault(id), perState.GetValueOrDefault(id)))
                .OrderByDescending(r => r.Targeted).ThenBy(r => r.StateName)
                .ToList();

            if (perState.GetValueOrDefault(NoState) is { Targeted: > 0 } notRecorded)
            {
                rows.Add(StateRow(null, StateNotSplit, 0, notRecorded));
            }

            return rows;

            AnalyticsStateRow StateRow(int? id, string name, int campaigns, Unique? people)
            {
                people ??= new Unique(0, 0);
                return new AnalyticsStateRow
                {
                    StateId = id,
                    StateName = name,
                    Campaigns = campaigns,
                    Targeted = people.Targeted,
                    Responded = people.Responded,
                    NonResponded = NonResponded(people.Targeted, people.Responded),
                    ResponseRate = Rate(people.Responded, people.Targeted),
                    Channels = perStateChannel.GetValueOrDefault(id ?? NoState) ?? new(),
                };
            }
        }

        private static List<AnalyticsChannelFunnel> BuildDeliveryFunnels(List<AnalyticsChannelRow> channels, List<AttemptBucket> buckets, List<Fact> facts)
        {
            var funnels = new List<AnalyticsChannelFunnel>();
            foreach (AnalyticsChannelRow row in channels.Where(c => c.Initiated > 0))
            {
                var stages = new List<AnalyticsStage>();
                if (IsCallChannel(row.Channel))
                {
                    long handedOver = Distinct(facts.Where(f => ChannelOf(f.CampaignChannel) == row.Channel && f.Initiated));
                    stages.Add(new() { Key = "dialer", Label = "Sent to dialer", Value = handedOver });
                    stages.Add(new() { Key = "placed", Label = "Calls placed", Value = row.Initiated });
                    stages.Add(new() { Key = "connected", Label = "Connected", Value = row.Delivered });
                }
                else
                {
                    stages.Add(new() { Key = "sent", Label = "Sent", Value = row.Initiated });
                    stages.Add(new() { Key = "delivered", Label = "Delivered", Value = row.Delivered });
                    if (row.Channel == WhatsApp)
                    {
                        long read = buckets.Where(b => b.Channel == WhatsApp && WhatsAppStatus.IsRead(b.Status)).Sum(b => b.Count);
                        stages.Add(new() { Key = "read", Label = "Read", Value = read });
                    }
                }

                stages.Add(new() { Key = "responded", Label = "Responded", Value = row.Responded });
                funnels.Add(new AnalyticsChannelFunnel { Channel = row.Channel, Label = row.Label, Stages = stages });
            }

            return funnels;
        }

        private IQueryable<FormResponse> ResponsesIn(List<int> campaignIds) =>
            _db.FormResponses.AsNoTracking().Where(f => campaignIds.Contains(f.CampaignId));

        private async Task<List<AnalyticsDailyPoint>> BuildTimelineAsync(
            List<CampaignInfo> viewed, Dictionary<int, Unique> perCampaign, List<AttemptBucket> buckets,
            List<int> campaignIds, CancellationToken cancellationToken)
        {
            var days = new SortedDictionary<DateTime, AnalyticsDailyPoint>();
            AnalyticsDailyPoint At(DateTime day)
            {
                if (!days.TryGetValue(day, out AnalyticsDailyPoint? point))
                {
                    point = new AnalyticsDailyPoint { Date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) };
                    days[day] = point;
                }

                return point;
            }

            foreach (CampaignInfo c in viewed)
            {
                long targeted = perCampaign.GetValueOrDefault(c.Id)?.Targeted ?? 0;
                if (targeted > 0)
                {
                    At(c.Created.AddMinutes(IstOffsetMinutes).Date).Targeted += targeted;
                }
            }

            foreach (AttemptBucket b in buckets.Where(b => b.Day is not null))
            {
                AnalyticsDailyPoint point = At(b.Day!.Value);
                point.Initiated += b.Count;
                if (OutcomeOf(b.Channel, b.Status) == Delivered) point.Delivered += b.Count;
            }

            if (campaignIds.Count > 0)
            {
                var perDay = await ResponsesIn(campaignIds)
                    .Where(f => f.Disposition == null || f.Disposition == ResponseDisposition.Completed)
                    .Select(f => new { f.ReferenceId, Day = f.SubmittedDate.AddMinutes(IstOffsetMinutes).Date })
                    .GroupBy(f => f.Day)
                    .Select(g => new { Day = g.Key, Count = g.Select(f => f.ReferenceId).Distinct().LongCount() })
                    .ToListAsync(cancellationToken);
                foreach (var d in perDay)
                {
                    At(d.Day).Responded += d.Count;
                }
            }

            return days.Values.ToList();
        }

        private async Task<List<AnalyticsAgentRow>> BuildAgentsAsync(List<int> campaignIds, CancellationToken cancellationToken)
        {
            if (campaignIds.Count == 0)
            {
                return new List<AnalyticsAgentRow>();
            }

            return await ResponsesIn(campaignIds)
                .Where(f => f.AgentId != null && f.AgentId != "")
                .GroupBy(f => f.AgentId!)
                .Select(g => new AnalyticsAgentRow
                {
                    AgentId = g.Key,
                    Handled = g.LongCount(),
                    Successful = g.LongCount(f => f.Disposition == null || f.Disposition == ResponseDisposition.Completed),
                })
                .OrderByDescending(a => a.Handled).ThenBy(a => a.AgentId)
                .Take(TopAgentCount)
                .ToListAsync(cancellationToken);
        }
    }
}
