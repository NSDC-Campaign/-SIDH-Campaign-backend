using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Nsdc;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Nsdc;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>Statuses of an NSDC sync run.</summary>
    public static class NsdcSyncStatus
    {
        /// <summary>A part of a run that has not started yet.</summary>
        public const string Pending = "Pending";
        public const string Queued = "Queued";
        public const string Running = "Running";
        public const string Succeeded = "Succeeded";
        public const string Failed = "Failed";

        /// <summary>Ended by a person with "Stop sync". Continued by the next sync of the same kind, like a failed one.</summary>
        public const string Stopped = "Stopped";
    }

    /// <summary>
    /// "Stop sync": the request is written in the running run's Error column (empty until a run ends), so it reaches the
    /// sync whichever server runs it, with no extra column. The worker looks for it every few seconds.
    /// </summary>
    public static class NsdcSyncStop
    {
        public const string Prefix = "Stopping: asked by ";

        public static string Request(string by) => Prefix + by;

        /// <summary>Who asked a running sync to stop; null when nobody did.</summary>
        public static string? AskedBy(string? error) =>
            error is not null && error.StartsWith(Prefix, StringComparison.Ordinal) ? error[Prefix.Length..] : null;

        public static string DoneText(string by, int resumeWithinHours) =>
            $"Stopped by {by}. The records saved so far are kept"
            + (resumeWithinHours > 0 ? $"; starting the same sync again within {resumeWithinHours} hours continues from here." : ".");
    }

    public static class NsdcSyncTrigger
    {
        /// <summary>The scheduled full sync (twice a year).</summary>
        public const string Schedule = "Schedule";
        public const string Manual = "Manual";

        /// <summary>The nightly sync of the previous day's certificates.</summary>
        public const string Daily = "Daily";

        /// <summary>
        /// True for a sync a person started: the first error ends the whole run, without trying again, so they see it at
        /// once and decide. The automatic syncs run at night with nobody watching, so those keep trying.
        /// </summary>
        public static bool StopsAtFirstError(string? trigger) => string.Equals(trigger, Manual, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>When the scheduled sync is due. Pure functions, so the rules can be tested without a clock or a database.</summary>
    public static class NsdcSyncSchedule
    {
        /// <summary>India Standard Time is UTC+05:30 all year (no daylight saving).</summary>
        public static readonly TimeSpan IstOffset = TimeSpan.FromMinutes(330);

        /// <summary>The scheduled start (UTC) in one month: that day (or the month's last day) at that Indian time.</summary>
        public static DateTime StartUtc(int year, int month, int day, TimeOnly atIst)
        {
            int d = Math.Clamp(day, 1, DateTime.DaysInMonth(year, month));
            return new DateTime(year, month, d) + atIst.ToTimeSpan() - IstOffset;
        }

        /// <summary>The latest scheduled start (UTC) at or before now, or null when no month is set.</summary>
        public static DateTime? LastStartUtc(DateTime utcNow, IReadOnlyCollection<int> months, int day, TimeOnly atIst)
        {
            DateTime ist = utcNow + IstOffset;
            var first = new DateTime(ist.Year, ist.Month, 1);
            for (int back = 0; back <= 12; back++)
            {
                DateTime m = first.AddMonths(-back);
                if (months.Contains(m.Month) && StartUtc(m.Year, m.Month, day, atIst) is var start && start <= utcNow)
                {
                    return start;
                }
            }

            return null;
        }

        /// <summary>The next scheduled start (UTC) after now, or null when no month is set.</summary>
        public static DateTime? NextStartUtc(DateTime utcNow, IReadOnlyCollection<int> months, int day, TimeOnly atIst)
        {
            DateTime ist = utcNow + IstOffset;
            var first = new DateTime(ist.Year, ist.Month, 1);
            for (int ahead = 0; ahead <= 12; ahead++)
            {
                DateTime m = first.AddMonths(ahead);
                if (months.Contains(m.Month) && StartUtc(m.Year, m.Month, day, atIst) is var start && start > utcNow)
                {
                    return start;
                }
            }

            return null;
        }

        /// <summary>
        /// True when a scheduled run should start now: a scheduled date has passed, no run has succeeded since then, fewer
        /// than <paramref name="maxAttempts"/> scheduled runs were tried for it, the last failure is older than
        /// <paramref name="retryAfterMinutes"/>, and (for the first attempt) the date is no more than
        /// <paramref name="catchUpDays"/> days ago, so a newly deployed app does not start a sync for a long-past date.
        /// </summary>
        public static bool ShouldStart(
            DateTime utcNow, DateTime? lastStartUtc, IReadOnlyCollection<NsdcSyncRun> runsSinceStart,
            int retryAfterMinutes, int maxAttempts, int catchUpDays, string trigger = NsdcSyncTrigger.Schedule)
        {
            if (lastStartUtc is not DateTime start)
            {
                return false;
            }

            if (runsSinceStart.Any(r => r.Status is NsdcSyncStatus.Succeeded or NsdcSyncStatus.Running or NsdcSyncStatus.Queued))
            {
                return false;
            }

            // Someone stopped the automatic sync: it does not start itself again for this date.
            if (runsSinceStart.Any(r => r.Status == NsdcSyncStatus.Stopped && r.Trigger != NsdcSyncTrigger.Manual))
            {
                return false;
            }

            int attempts = runsSinceStart.Count(r => r.Trigger == trigger);
            if (attempts >= Math.Max(1, maxAttempts))
            {
                return false;
            }

            if (attempts == 0 && utcNow - start > TimeSpan.FromDays(Math.Max(0, catchUpDays)))
            {
                return false;
            }

            DateTime? lastFailure = runsSinceStart.Where(r => r.Status == NsdcSyncStatus.Failed).Max(r => (DateTime?)(r.FinishedAt ?? r.CreatedAt));
            return lastFailure is null || utcNow - lastFailure.Value >= TimeSpan.FromMinutes(Math.Max(1, retryAfterMinutes));
        }

        /// <summary>The latest daily start (UTC) at or before now: today at that Indian time, or yesterday's if not yet reached.</summary>
        public static DateTime LastDailyStartUtc(DateTime utcNow, TimeOnly atIst)
        {
            DateTime todayIst = (utcNow + IstOffset).Date;
            DateTime start = todayIst + atIst.ToTimeSpan() - IstOffset;
            return start <= utcNow ? start : start.AddDays(-1);
        }

        /// <summary>The next daily start (UTC) after now.</summary>
        public static DateTime NextDailyStartUtc(DateTime utcNow, TimeOnly atIst) => LastDailyStartUtc(utcNow, atIst).AddDays(1);

        /// <summary>The certificate date a daily sync fetches: the Indian day before the day it starts.</summary>
        public static DateOnly DailyDate(DateTime dailyStartUtc) =>
            DateOnly.FromDateTime(dailyStartUtc + IstOffset).AddDays(-1);

        /// <summary>
        /// Whether a run since the daily start already does the daily sync's work for <paramref name="day"/>: a full sync
        /// (every state, every date) that has not failed, or a sync of every state whose dates include that day. A full sync
        /// someone stopped counts only if it was the automatic one: stopping that must not start the daily sync at once.
        /// </summary>
        public static bool CoversDay(NsdcSyncRun run, DateOnly day) =>
            run.States is null
            && (run.FromDate is null
                ? run.Status != NsdcSyncStatus.Failed
                    && !(run.Status == NsdcSyncStatus.Stopped && run.Trigger == NsdcSyncTrigger.Manual)
                : run.FromDate <= day && run.ToDate >= day);

        /// <summary>
        /// The on-screen "Automatic sync" switch: a scheduled date counts only when the switch is on and was turned on
        /// before that date, so turning it on never starts a sync at once for a date that has already passed.
        /// </summary>
        public static bool AutoSyncAllows(DateTime? autoSyncSinceUtc, DateTime scheduledStartUtc) =>
            autoSyncSinceUtc is DateTime since && scheduledStartUtc >= since;

        /// <summary>
        /// Whether a pass may mark the records it did not receive as "not seen": only when it received at least
        /// <paramref name="minShare"/> of the total the API reported, so a short run never marks everyone as gone.
        /// </summary>
        public static bool MayMarkMissing(int distinctReceived, int totalReported, double minShare) =>
            totalReported > 0 && distinctReceived >= totalReported * Math.Clamp(minShare, 0.5, 1.0);
    }


    /// <summary>
    /// Copies the NSDC PMKVY Certified Candidates API into dbo.NsdcCandidates. A run has parts: one per scheme for a
    /// full sync (every state), or one per scheme and state for a sync of selected states. In a full sync, a few pages
    /// are fetched ahead while the current one is saved (NsdcApi:Parallel), and pages are still saved in order; in a
    /// state sync, a few states are fetched side by side. Pages are collected into batches (NsdcApi:WriteBatchSize
    /// records), and each batch is copied into dbo.NsdcCandidateStage and merged in one SQL statement: a record new to the
    /// table is added, a changed one is updated, and an unchanged one only has its "last seen" moved on. Names and phone
    /// numbers are encrypted before they leave the app. After a complete part, the rows of that part (its scheme, and its
    /// state for a state sync) the API did not return are marked "not seen" (never deleted). Each part saves its place
    /// after every batch, so a sync that stops part-way is continued by the next sync of the same kind.
    /// </summary>
    public sealed class NsdcSyncService : INsdcSyncService
    {
        /// <summary>Time allowed for one database statement of the sync (a merge of a batch, the "not seen" update).</summary>
        private const int CommandTimeoutSeconds = 600;

        /// <summary>Most states one sync may ask for.</summary>
        public const int MaxStates = 60;

        /// <summary>The stored values of a record, in the order of dbo.NsdcCandidateStage after its key columns.</summary>
        private static readonly string[] DataColumns =
        {
            "SchemeName", "SubSchemeName", "TrainingType", "TcId", "TcName", "TpId", "TpName", "TcState", "TcDistrict",
            "QpCode", "SectorName", "JobRole", "TrackBatch", "BatchStartDate", "BatchEndDate", "FirstCertifiedDate",
            "CanState", "CanStateId", "Gender", "NameEncrypted", "PhoneEncrypted",
        };

        private static readonly string MergeSql = BuildMergeSql();

        /// <summary>
        /// A running sync whose heartbeat is older than this has stopped (the app restarted or was stopped). A running sync
        /// beats every <see cref="HeartbeatEvery"/> however long one database statement takes, so this can be short: after
        /// a restart the page stops showing the old sync as running, and new syncs can start, within a few minutes.
        /// </summary>
        private static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(3);

        /// <summary>How often a running sync records that it is still alive.</summary>
        private static readonly TimeSpan HeartbeatEvery = TimeSpan.FromMinutes(1);

        /// <summary>How often a running sync looks whether someone pressed "Stop sync".</summary>
        private static readonly TimeSpan StopCheckEvery = TimeSpan.FromSeconds(3);

        /// <summary>
        /// How long after a sync ends the page keeps showing the counts of the sync before it, while the new counts are
        /// worked out. After that, if they were never saved, the page works them out itself.
        /// </summary>
        private static readonly TimeSpan CountsWait = TimeSpan.FromHours(1);

        /// <summary>Waits before the 2nd, 3rd and 4th try of a page that failed with a timeout or server error (automatic syncs only).</summary>
        private static readonly TimeSpan[] RetryDelays = { TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(90) };

        private readonly SidhContext _db;
        private readonly INsdcApiClient _api;
        private readonly ICandidateDataProtector _protector;
        private readonly IOptionsMonitor<NsdcApiSettings> _settings;
        private readonly SidhSettings _sidh;
        private readonly IServiceProvider _services;
        private readonly IMemoryCache _cache;
        private readonly ILogger<NsdcSyncService> _logger;

        /// <summary>Parts run side by side but share one database context, so they use it one at a time.</summary>
        private readonly SemaphoreSlim _dbGate = new(1, 1);

        public NsdcSyncService(
            SidhContext db,
            INsdcApiClient api,
            ICandidateDataProtector protector,
            IOptionsMonitor<NsdcApiSettings> settings,
            IOptions<SidhSettings> sidh,
            IServiceProvider services,
            IMemoryCache cache,
            ILogger<NsdcSyncService> logger)
        {
            _db = db;
            _api = api;
            _protector = protector;
            _settings = settings;
            _sidh = sidh.Value;
            _services = services;
            _cache = cache;
            _logger = logger;
        }

        /// <summary>Required settings that are missing, including the encryption key.</summary>
        private List<string> Missing()
        {
            var missing = _settings.CurrentValue.MissingSettings().ToList();
            if (!_protector.IsConfigured)
            {
                missing.Add("Candidates__EncryptionKey");
            }

            return missing;
        }

        public async Task<(int RunId, bool Queued)> RequestRunAsync(
            int? userId, IReadOnlyCollection<string>? states = null, DateOnly? fromDate = null, DateOnly? toDate = null,
            CancellationToken cancellationToken = default)
        {
            NsdcSyncRun? open = await _db.NsdcSyncRuns
                .Where(r => r.Status == NsdcSyncStatus.Queued || r.Status == NsdcSyncStatus.Running)
                .OrderBy(r => r.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (open is not null)
            {
                return (open.Id, false);
            }

            var run = new NsdcSyncRun
            {
                Status = NsdcSyncStatus.Queued,
                Trigger = NsdcSyncTrigger.Manual,
                RequestedByUserId = userId,
                CreatedAt = DateTime.UtcNow,
                States = StatesText(states),
                FromDate = fromDate is not null && toDate is not null ? fromDate : null,
                ToDate = fromDate is not null && toDate is not null ? toDate : null,
            };
            _db.NsdcSyncRuns.Add(run);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (IsOneOpenRunClash(ex))
            {
                // Someone else queued a sync at the same moment: return theirs.
                _db.Entry(run).State = EntityState.Detached;
                int existing = await _db.NsdcSyncRuns
                    .Where(r => r.Status == NsdcSyncStatus.Queued || r.Status == NsdcSyncStatus.Running)
                    .OrderBy(r => r.Id)
                    .Select(r => r.Id)
                    .FirstAsync(cancellationToken);
                return (existing, false);
            }

            return (run.Id, true);
        }

        /// <summary>A state as it is sent to NSDC's state filter: spaces tidied, upper case (e.g. "UTTARAKHAND").</summary>
        public static string CleanState(string? state) =>
            string.Join(' ', (state ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

        /// <summary>A state reduced for matching spellings: "Jammu & Kashmir" and "JAMMU AND KASHMIR" match.</summary>
        public static string StateKey(string? state) => CleanState((state ?? "").Replace("&", " AND "));

        /// <summary>The states of a run as stored (cleaned, without repeats, sorted, joined by "|"); null for none.</summary>
        public static string? StatesText(IEnumerable<string>? states)
        {
            List<string> list = (states ?? Array.Empty<string>())
                .Select(CleanState)
                .Where(s => s.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.Ordinal)
                .ToList();
            return list.Count == 0 ? null : string.Join("|", list);
        }

        public static IReadOnlyList<string> SplitStates(string? text) =>
            string.IsNullOrWhiteSpace(text) ? Array.Empty<string>() : text.Split('|', StringSplitOptions.RemoveEmptyEntries);

        /// <summary>Longest "Sync by date" range: a longer one should be a full sync.</summary>
        public const int MaxDateRangeMonths = 12;

        /// <summary>Today in India (the dates on the page and in NSDC's filter are Indian dates).</summary>
        public static DateOnly TodayIst(DateTime utcNow) => DateOnly.FromDateTime(utcNow + NsdcSyncSchedule.IstOffset);

        /// <summary>
        /// Checks the certificate dates of "Sync by date": none (not limited by date), or both, From not after To, To not
        /// after today, and at most <see cref="MaxDateRangeMonths"/> months. Returns the problem in words, or null.
        /// </summary>
        public static string? CheckDates(DateOnly? fromDate, DateOnly? toDate, DateOnly today)
        {
            if (fromDate is null && toDate is null)
            {
                return null;
            }

            if (fromDate is not DateOnly from || toDate is not DateOnly to)
            {
                return "Choose both a From date and a To date.";
            }

            if (from > to)
            {
                return "The From date must be on or before the To date.";
            }

            if (to > today)
            {
                return "The To date cannot be later than today.";
            }

            if (to > from.AddMonths(MaxDateRangeMonths))
            {
                return $"Choose at most {MaxDateRangeMonths} months. For more, use Sync all states.";
            }

            return null;
        }

        /// <summary>A run's dates in words, e.g. "1 Nov 2026 to 15 Dec 2026"; null for a run not limited by date.</summary>
        public static string? DatesText(DateOnly? fromDate, DateOnly? toDate) =>
            fromDate is DateOnly from && toDate is DateOnly to
                ? from.ToString("d MMM yyyy", CultureInfo.InvariantCulture) + " to " + to.ToString("d MMM yyyy", CultureInfo.InvariantCulture)
                : null;

        public async Task<NsdcStopResult> RequestStopAsync(int runId, int? userId, CancellationToken cancellationToken = default)
        {
            string by = (userId is int id
                ? await _db.Users.AsNoTracking().Where(u => u.UserId == id).Select(u => u.UserName).FirstOrDefaultAsync(cancellationToken)
                : null) ?? "a user";

            // Still waiting: it never starts.
            DateTime now = DateTime.UtcNow;
            string before = $"Stopped by {by} before it started.";
            int ended = await _db.NsdcSyncRuns
                .Where(r => r.Id == runId && r.Status == NsdcSyncStatus.Queued)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, NsdcSyncStatus.Stopped)
                    .SetProperty(r => r.FinishedAt, now)
                    .SetProperty(r => r.Error, before),
                    cancellationToken);
            if (ended == 1)
            {
                return NsdcStopResult.Stopped;
            }

            string request = NsdcSyncStop.Request(by);
            int asked = await _db.NsdcSyncRuns
                .Where(r => r.Id == runId && r.Status == NsdcSyncStatus.Running
                    && (r.Error == null || !r.Error.StartsWith(NsdcSyncStop.Prefix)))
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Error, request), cancellationToken);
            if (asked == 1)
            {
                return NsdcStopResult.Stopping;
            }

            return await _db.NsdcSyncRuns.AnyAsync(r => r.Id == runId && r.Status == NsdcSyncStatus.Running, cancellationToken)
                ? NsdcStopResult.AlreadyStopping
                : NsdcStopResult.NotRunning;
        }

        public async Task<int?> ClaimNextAsync(CancellationToken cancellationToken = default)
        {
            DateTime now = DateTime.UtcNow;

            // A run whose heartbeat stopped: the app restarted or stopped during it. What it saved is kept.
            DateTime staleBefore = now - StaleAfter;
            int resumeHours = _settings.CurrentValue.ResumeWithinHours;
            var askedToStop = await _db.NsdcSyncRuns.AsNoTracking()
                .Where(r => r.Status == NsdcSyncStatus.Running && (r.HeartbeatAt ?? r.StartedAt ?? r.CreatedAt) < staleBefore
                    && r.Error != null && r.Error.StartsWith(NsdcSyncStop.Prefix))
                .Select(r => new { r.Id, r.Error })
                .ToListAsync(cancellationToken);
            foreach (var asked in askedToStop)
            {
                string done = NsdcSyncStop.DoneText(NsdcSyncStop.AskedBy(asked.Error)!, resumeHours);
                await _db.NsdcSyncRuns
                    .Where(r => r.Id == asked.Id && r.Status == NsdcSyncStatus.Running)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Status, NsdcSyncStatus.Stopped)
                        .SetProperty(r => r.FinishedAt, now)
                        .SetProperty(r => r.Error, done),
                        cancellationToken);
            }

            await _db.NsdcSyncRuns
                .Where(r => r.Status == NsdcSyncStatus.Running && (r.HeartbeatAt ?? r.StartedAt ?? r.CreatedAt) < staleBefore)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.Status, NsdcSyncStatus.Failed)
                    .SetProperty(r => r.FinishedAt, now)
                    .SetProperty(r => r.Error, "Stopped part-way: the app restarted or stopped during the sync. The records saved so far are kept, and the next sync of the same kind continues from where this one stopped."),
                    cancellationToken);

            if (await _db.NsdcSyncRuns.AnyAsync(r => r.Status == NsdcSyncStatus.Running, cancellationToken))
            {
                return null;
            }

            int? queued = await _db.NsdcSyncRuns
                .Where(r => r.Status == NsdcSyncStatus.Queued)
                .OrderBy(r => r.Id)
                .Select(r => (int?)r.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (queued is int id)
            {
                int claimed;
                try
                {
                    claimed = await _db.NsdcSyncRuns
                        .Where(r => r.Id == id && r.Status == NsdcSyncStatus.Queued)
                        .ExecuteUpdateAsync(s => s
                            .SetProperty(r => r.Status, NsdcSyncStatus.Running)
                            .SetProperty(r => r.StartedAt, now)
                            .SetProperty(r => r.HeartbeatAt, now),
                            cancellationToken);
                }
                catch (Exception ex) when (IsOneOpenRunClash(ex))
                {
                    return null; // another server started a sync at the same moment
                }

                return claimed == 1 ? id : null;
            }

            NsdcApiSettings settings = _settings.CurrentValue;
            if (!settings.ScheduleEnabled || Missing().Count > 0)
            {
                return null;
            }

            // Off until a user turns on "Automatic sync" on the sync page; when off, failed scheduled syncs are not retried either.
            DateTime? autoSince = await ReadAutoSyncSinceAsync(cancellationToken);
            if (autoSince is null)
            {
                return null;
            }

            // The full sync first: on its dates it also brings in the previous day's certificates, so the daily sync waits.
            NsdcSyncRun? run = await DueFullSyncAsync(now, settings, autoSince, cancellationToken)
                ?? await DueDailySyncAsync(now, settings, autoSince, cancellationToken);
            if (run is null)
            {
                return null;
            }

            _db.NsdcSyncRuns.Add(run);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (IsOneOpenRunClash(ex))
            {
                // Another server started the scheduled sync at the same moment.
                _db.Entry(run).State = EntityState.Detached;
                return null;
            }

            return run.Id;
        }

        /// <summary>The scheduled full sync (twice a year), when it is due now; null otherwise. Not saved yet.</summary>
        private async Task<NsdcSyncRun?> DueFullSyncAsync(
            DateTime now, NsdcApiSettings settings, DateTime? autoSince, CancellationToken cancellationToken)
        {
            if (NsdcSyncSchedule.LastStartUtc(now, settings.CleanMonths(), settings.ScheduleDay, settings.ScheduleAt()) is not DateTime start
                || !NsdcSyncSchedule.AutoSyncAllows(autoSince, start))
            {
                return null;
            }

            // Only full syncs count: a sync of some states or of some dates does not stand in for the scheduled sync.
            List<NsdcSyncRun> sinceStart = await _db.NsdcSyncRuns.AsNoTracking()
                .Where(r => r.CreatedAt >= start && r.States == null && r.FromDate == null)
                .ToListAsync(cancellationToken);
            if (!NsdcSyncSchedule.ShouldStart(now, start, sinceStart, settings.RetryAfterMinutes, settings.MaxAttempts, settings.CatchUpDays))
            {
                return null;
            }

            return new NsdcSyncRun
            {
                Status = NsdcSyncStatus.Running,
                Trigger = NsdcSyncTrigger.Schedule,
                CreatedAt = now,
                StartedAt = now,
                HeartbeatAt = now,
            };
        }

        /// <summary>
        /// The daily sync of the previous day's certificates (every scheme and state), when it is due now; null otherwise.
        /// It is not needed when a full sync, or a "Sync by date" of every state that includes that day, has run since the
        /// daily start. A failed one is tried again like the full sync, but only on its own day: a missed day is not made up.
        /// </summary>
        private async Task<NsdcSyncRun?> DueDailySyncAsync(
            DateTime now, NsdcApiSettings settings, DateTime? autoSince, CancellationToken cancellationToken)
        {
            if (!settings.DailyEnabled)
            {
                return null;
            }

            DateTime start = NsdcSyncSchedule.LastDailyStartUtc(now, settings.DailyAt());
            if (!NsdcSyncSchedule.AutoSyncAllows(autoSince, start))
            {
                return null;
            }

            DateOnly day = NsdcSyncSchedule.DailyDate(start);
            List<NsdcSyncRun> sinceStart = (await _db.NsdcSyncRuns.AsNoTracking()
                    .Where(r => r.CreatedAt >= start && r.States == null)
                    .ToListAsync(cancellationToken))
                .Where(r => NsdcSyncSchedule.CoversDay(r, day))
                .ToList();
            if (!NsdcSyncSchedule.ShouldStart(
                    now, start, sinceStart, settings.RetryAfterMinutes, settings.MaxAttempts, catchUpDays: 1, NsdcSyncTrigger.Daily))
            {
                return null;
            }

            return new NsdcSyncRun
            {
                Status = NsdcSyncStatus.Running,
                Trigger = NsdcSyncTrigger.Daily,
                CreatedAt = now,
                StartedAt = now,
                HeartbeatAt = now,
                FromDate = day,
                ToDate = day,
            };
        }

        /// <summary>
        /// True when a save broke the rule of at most one queued and one running sync (index UX_NsdcSyncRuns_OneOpen).
        /// That happens when two API servers start or queue a sync at the same moment.
        /// </summary>
        public static bool IsOneOpenRunClash(Exception ex)
        {
            for (Exception? e = ex; e is not null; e = e.InnerException)
            {
                if (e is SqlException sql && (sql.Number == 2601 || sql.Number == 2627)
                    && sql.Message.Contains("UX_NsdcSyncRuns_OneOpen", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        public async Task ProcessAsync(int runId, CancellationToken cancellationToken = default)
        {
            // The heartbeat goes on in the background, on its own connection, so a long statement (a big merge, the
            // counts) does not make a working sync look stopped.
            using var stopBeat = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Task beat = BeatAsync(runId, stopBeat.Token);
            using var stop = new StopRequest();
            Task watch = WatchForStopAsync(runId, stop, stopBeat.Token);
            try
            {
                await ProcessRunAsync(runId, stop, cancellationToken);
            }
            finally
            {
                stopBeat.Cancel();
                await beat;
                await watch;
            }
        }

        /// <summary>Set once someone asks the running sync to stop.</summary>
        private sealed class StopRequest : IDisposable
        {
            private readonly CancellationTokenSource _asked = new();
            private volatile string? _by;

            public string? By => _by;

            public CancellationToken Token => _asked.Token;

            public void Ask(string by)
            {
                _by = by;
                _asked.Cancel();
            }

            public void Dispose() => _asked.Dispose();
        }

        /// <summary>Looks every <see cref="StopCheckEvery"/>, on its own connection, whether someone pressed "Stop sync".</summary>
        private async Task WatchForStopAsync(int runId, StopRequest stop, CancellationToken ended)
        {
            using var timer = new PeriodicTimer(StopCheckEvery);
            try
            {
                while (await timer.WaitForNextTickAsync(ended))
                {
                    try
                    {
                        await using AsyncServiceScope scope = _services.CreateAsyncScope();
                        SidhContext db = scope.ServiceProvider.GetRequiredService<SidhContext>();
                        string? note = await db.NsdcSyncRuns.AsNoTracking()
                            .Where(r => r.Id == runId && r.Status == NsdcSyncStatus.Running)
                            .Select(r => r.Error)
                            .FirstOrDefaultAsync(ended);
                        if (NsdcSyncStop.AskedBy(note) is string by)
                        {
                            _logger.LogInformation("NSDC sync {RunId}: asked to stop.", runId);
                            stop.Ask(by);
                            return;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException && !ended.IsCancellationRequested)
                    {
                        _logger.LogWarning(ex, "Could not check whether NSDC sync {RunId} was asked to stop; checking again shortly.", runId);
                    }
                }
            }
            catch (Exception) when (ended.IsCancellationRequested)
            {
                // The run ended.
            }
        }

        /// <summary>Records every <see cref="HeartbeatEvery"/> that the run is still going, until it ends.</summary>
        private async Task BeatAsync(int runId, CancellationToken stop)
        {
            using var timer = new PeriodicTimer(HeartbeatEvery);
            try
            {
                while (await timer.WaitForNextTickAsync(stop))
                {
                    try
                    {
                        await using AsyncServiceScope scope = _services.CreateAsyncScope();
                        SidhContext db = scope.ServiceProvider.GetRequiredService<SidhContext>();
                        await db.NsdcSyncRuns
                            .Where(r => r.Id == runId && r.Status == NsdcSyncStatus.Running)
                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.HeartbeatAt, DateTime.UtcNow), stop);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogWarning(ex, "Could not record the heartbeat of NSDC sync {RunId}; trying again in a minute.", runId);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // The run ended.
            }
        }

        private async Task ProcessRunAsync(int runId, StopRequest stop, CancellationToken cancellationToken)
        {
            NsdcSyncRun run = await _db.NsdcSyncRuns.FirstAsync(r => r.Id == runId, cancellationToken);
            NsdcApiSettings settings = _settings.CurrentValue;
            bool succeeded = false;
            var parts = new List<NsdcSyncPart>();
            _db.Database.SetCommandTimeout(CommandTimeoutSeconds);

            try
            {
                List<string> missing = Missing();
                if (missing.Count > 0)
                {
                    throw new NsdcApiException("Not configured. Set these App Service settings: " + string.Join(", ", missing) + ".", false);
                }

                IReadOnlyList<string> schemes = settings.CleanSchemes();
                if (schemes.Count == 0)
                {
                    throw new NsdcApiException("No scheme is configured (NsdcApi:Schemes).", false);
                }

                run.Schemes = string.Join(",", schemes);
                IReadOnlyList<string> states = SplitStates(run.States);

                // The last sync of the same kind: if it stopped part-way not long ago, this one continues it. One that was
                // stopped while still waiting fetched nothing, so it is passed over.
                NsdcSyncRun? previous = await _db.NsdcSyncRuns.AsNoTracking()
                    .Where(r => r.Id < run.Id && r.StartedAt != null && r.FinishedAt != null && r.Schemes == run.Schemes && r.States == run.States
                        && r.FromDate == run.FromDate && r.ToDate == run.ToDate)
                    .OrderByDescending(r => r.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                List<NsdcSyncPart> previousParts = previous is null
                    ? new List<NsdcSyncPart>()
                    : await _db.NsdcSyncParts.AsNoTracking().Where(p => p.RunId == previous.Id).ToListAsync(cancellationToken);
                parts = PlanParts(run.Id, schemes, states, previous, previousParts, settings, DateTime.UtcNow);
                _db.NsdcSyncParts.AddRange(parts);
                await _db.SaveChangesAsync(cancellationToken);

                List<NsdcSyncPart> todo = parts.Where(p => p.Status == NsdcSyncStatus.Pending).ToList();
                if (previous is not null && parts.Any(p => p.CycleRunId != run.Id))
                {
                    _logger.LogInformation("NSDC sync {RunId} continues run {PreviousId}: {Left} of {Parts} part(s) left.",
                        run.Id, previous.Id, todo.Count, parts.Count);
                }

                // Left-overs of a sync that stopped in the middle of a batch.
                await _db.Database.ExecuteSqlRawAsync("DELETE FROM dbo.NsdcCandidateStage", cancellationToken);

                int parallel = Math.Clamp(settings.Parallel, 1, 6);
                bool stopAtFirstError = NsdcSyncTrigger.StopsAtFirstError(run.Trigger);
                using var halt = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);

                async Task SyncAsync(NsdcSyncPart part, int ahead, CancellationToken ct)
                {
                    if (halt.IsCancellationRequested)
                    {
                        return;
                    }

                    await SyncPartAsync(run, part, ahead, settings, halt.Token, ct);
                    if (stopAtFirstError && part.Status == NsdcSyncStatus.Failed)
                    {
                        halt.Cancel();
                    }
                }

                _logger.LogInformation("NSDC sync {RunId} started ({Trigger}) for {Schemes}, {States}, {Dates}.",
                    run.Id, run.Trigger, run.Schemes, states.Count == 0 ? "every state" : $"{states.Count} state(s)",
                    DatesText(run.FromDate, run.ToDate) is string dates ? "certificates issued " + dates : "every certificate date");
                if (states.Count == 0)
                {
                    // One scheme at a time, with pages fetched ahead.
                    foreach (NsdcSyncPart part in todo)
                    {
                        await SyncAsync(part, parallel, cancellationToken);
                    }
                }
                else
                {
                    // A few states side by side, each one page at a time.
                    await Parallel.ForEachAsync(
                        todo,
                        new ParallelOptions { MaxDegreeOfParallelism = parallel, CancellationToken = cancellationToken },
                        async (part, ct) => await SyncAsync(part, 1, ct));
                }

                List<NsdcSyncPart> unfinished = parts.Where(p => p.Status != NsdcSyncStatus.Succeeded).ToList();
                if (unfinished.Count == 0)
                {
                    run.Status = NsdcSyncStatus.Succeeded;
                    succeeded = true;
                    _logger.LogInformation(
                        "NSDC sync {RunId} finished: {Pages} page(s), {Received} record(s) of {Total} reported; {Inserted} added, {Updated} updated, "
                        + "{Unchanged} unchanged, {Duplicates} repeated, {Skipped} without candidateId, {Missing} marked not seen, {Returned} back again.",
                        run.Id, run.PagesFetched, run.RecordsReceived, run.TotalReported, run.Inserted, run.Updated, run.Unchanged,
                        run.Duplicates, run.Skipped, run.MarkedMissing, run.Returned);
                }
                else
                {
                    // The part that failed, not one that was only waiting when the run stopped.
                    NsdcSyncPart first = unfinished.FirstOrDefault(p => p.Status == NsdcSyncStatus.Failed) ?? unfinished[0];
                    run.Status = NsdcSyncStatus.Failed;
                    run.Error = Cut(
                        stopAtFirstError
                            ? "Stopped at the first error, without trying again. The records saved so far are kept; start the same sync again to continue. "
                              + $"{PartName(first)}: {first.Error}"
                            : $"{unfinished.Count} of {parts.Count} part(s) did not finish; the next sync of the same kind continues them. "
                              + $"{PartName(first)}: {first.Error}", 2000);
                    if (stop.By is null)
                    {
                        _logger.LogError("NSDC sync {RunId} failed: {Error}", run.Id, run.Error);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                run.Status = NsdcSyncStatus.Failed;
                run.Error = "Stopped because the app was shutting down. The records saved so far are kept, and the next sync of the same kind continues from where this one stopped.";
            }
            catch (NsdcApiException ex)
            {
                run.Status = NsdcSyncStatus.Failed;
                run.Error = Cut(ex.Message, 2000);
                _logger.LogError("NSDC sync {RunId} failed: {Error}", run.Id, ex.Message);
            }
            catch (Exception ex)
            {
                run.Status = NsdcSyncStatus.Failed;
                run.Error = Cut($"Unexpected error ({ex.GetType().Name}): {ex.Message}", 2000);
                _logger.LogError(ex, "NSDC sync {RunId} failed with an unexpected error.", run.Id);
            }

            if (run.Status == NsdcSyncStatus.Failed && stop.By is string stoppedBy)
            {
                // Not a failure: someone pressed "Stop sync".
                run.Status = NsdcSyncStatus.Stopped;
                run.Error = NsdcSyncStop.DoneText(stoppedBy, settings.ResumeWithinHours);
                _logger.LogInformation("NSDC sync {RunId} stopped on request.", run.Id);
            }

            // Written even when it is null: a stop asked for just as the last page was saved leaves its request here.
            _db.Entry(run).Property(r => r.Error).IsModified = true;

            // Parts left unfinished keep their place (NextPage) for the next sync of the same kind.
            foreach (NsdcSyncPart part in parts.Where(p => p.Status is NsdcSyncStatus.Pending or NsdcSyncStatus.Running))
            {
                part.Status = NsdcSyncStatus.Failed;
                part.Error ??= "Not finished: the sync stopped.";
                part.FinishedAt = DateTime.UtcNow;
            }

            // The end is recorded at once, so the page shows the sync as finished as soon as its records are saved.
            run.FinishedAt = DateTime.UtcNow;
            run.HeartbeatAt = run.FinishedAt;
            try
            {
                await _db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                // The run stays "Running" and is closed as stopped part-way once its heartbeat is old.
                _logger.LogError(ex, "Could not record the end of NSDC sync {RunId}.", run.Id);
                return;
            }

            // Then the counts for the sync page, worked out here in the background rather than when the page is opened.
            // They read the whole table and can take minutes; until they are saved the page shows the earlier ones.
            if (!cancellationToken.IsCancellationRequested)
            {
                try
                {
                    string counts = JsonSerializer.Serialize(await CountAsync(cancellationToken));
                    await _db.NsdcSyncRuns
                        .Where(r => r.Id == run.Id)
                        .ExecuteUpdateAsync(s => s.SetProperty(r => r.CountsJson, counts), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // Shutting down: the page works them out when it is opened.
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Could not work out the counts after NSDC sync {RunId}; the sync page works them out when opened.", run.Id);
                }
            }

            if (_sidh.UsesNsdc && (succeeded || run.Inserted + run.Updated + run.MarkedMissing + run.Returned > 0))
            {
                // Campaigns see the new data at once rather than at the next check.
                try
                {
                    await _services.GetRequiredService<ISidhCandidateService>().RefreshAsync(cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "The candidate list could not be reloaded after NSDC sync {RunId}; it reloads at its next check.", run.Id);
                }
            }
        }

        /// <summary>
        /// The parts of a run: one per scheme (a full sync) or per scheme and state. When the last sync of the same kind
        /// failed or was stopped no more than NsdcApi:ResumeWithinHours ago, its finished parts are carried over (not fetched again) and
        /// its unfinished ones continue from their last saved page. Otherwise every part starts at page 1.
        /// </summary>
        public static List<NsdcSyncPart> PlanParts(
            int runId, IReadOnlyList<string> schemes, IReadOnlyList<string> states, NsdcSyncRun? previous,
            IReadOnlyCollection<NsdcSyncPart> previousParts, NsdcApiSettings settings, DateTime utcNow)
        {
            bool resume = previous is { Status: NsdcSyncStatus.Failed or NsdcSyncStatus.Stopped, FinishedAt: DateTime finished }
                && utcNow - finished <= TimeSpan.FromHours(Math.Max(0, settings.ResumeWithinHours));
            IReadOnlyList<string> partStates = states.Count == 0 ? new[] { "" } : states;
            var parts = new List<NsdcSyncPart>();
            foreach (string scheme in schemes)
            {
                foreach (string state in partStates)
                {
                    NsdcSyncPart? before = resume
                        ? previousParts.FirstOrDefault(p =>
                            string.Equals(p.Scheme, scheme, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(p.State, state, StringComparison.OrdinalIgnoreCase))
                        : null;
                    var part = new NsdcSyncPart
                    {
                        RunId = runId,
                        Scheme = scheme,
                        State = state,
                        Status = NsdcSyncStatus.Pending,
                        CycleRunId = runId,
                        PassStartedAt = utcNow,
                        NextPage = 1,
                    };

                    if (before is { Status: NsdcSyncStatus.Succeeded })
                    {
                        // Finished by the run this one continues: carried over, not fetched again.
                        part.Status = NsdcSyncStatus.Succeeded;
                        part.CycleRunId = before.CycleRunId;
                        part.PassStartedAt = before.PassStartedAt;
                        part.NextPage = null;
                        part.TotalReported = before.TotalReported;
                        part.StartedAt = before.StartedAt;
                        part.FinishedAt = before.FinishedAt;
                    }
                    else if (before is { NextPage: int page })
                    {
                        part.CycleRunId = before.CycleRunId;
                        part.PassStartedAt = before.PassStartedAt;
                        part.NextPage = Math.Max(1, page);
                    }

                    parts.Add(part);
                }
            }

            return parts;
        }

        private static string PartName(NsdcSyncPart part) => part.State.Length == 0 ? part.Scheme : $"{part.Scheme} {part.State}";

        private async Task InGateAsync(Func<Task> work, CancellationToken cancellationToken)
        {
            await _dbGate.WaitAsync(cancellationToken);
            try
            {
                await work();
            }
            finally
            {
                _dbGate.Release();
            }
        }

        /// <summary>
        /// Fetches and saves one part from its saved place to its last page, then marks the part's rows that were not
        /// returned as "not seen" (not for a run limited by date: it sees only some of the part's rows). Up to <paramref name="ahead"/> pages are fetched at once (once the number of pages is
        /// known); they are saved in page order. An error ends this part only: it is recorded on the part, which keeps
        /// its place, and the caller decides whether the other parts go on. <paramref name="halt"/> ends the part because
        /// another one failed or someone stopped the sync: fetching stops, a save under way is completed, and the part keeps its place.
        /// </summary>
        private async Task SyncPartAsync(
            NsdcSyncRun run, NsdcSyncPart part, int ahead, NsdcApiSettings settings, CancellationToken halt, CancellationToken cancellationToken)
        {
            string? state = part.State.Length == 0 ? null : part.State;
            string name = PartName(part);
            int pageSize = Math.Clamp(settings.PageSize, 1, 500);
            int batchSize = Math.Clamp(settings.WriteBatchSize, 500, 50000);
            int maxPages = Math.Max(1, settings.MaxPages);
            var batch = new Dictionary<string, NsdcCandidate>(StringComparer.OrdinalIgnoreCase);
            var fetching = new Queue<(int Page, Task<NsdcPage> Fetch)>();
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, halt);
            TimeSpan[] retryDelays = NsdcSyncTrigger.StopsAtFirstError(run.Trigger) ? Array.Empty<TimeSpan>() : RetryDelays;

            // Set when a retry note is shown on the page, so it is cleared again once a page arrives.
            int noted = 0;
            Func<string, Task> onRetry = note =>
            {
                Interlocked.Exchange(ref noted, 1);
                return NoteAsync(run.Id, part.Scheme, part.State, note);
            };

            try
            {
                await InGateAsync(async () =>
                {
                    part.Status = NsdcSyncStatus.Running;
                    part.StartedAt = DateTime.UtcNow;
                    await _db.SaveChangesAsync(cancellationToken);
                }, cancellationToken);

                int totalPages = 0;
                bool firstFetch = true;
                int next = part.NextPage ?? 1;
                for (; ; )
                {
                    halt.ThrowIfCancellationRequested();
                    int window = totalPages > 0 ? Math.Max(1, ahead) : 1;
                    while (fetching.Count < window && (totalPages == 0 || next <= totalPages) && next <= maxPages)
                    {
                        int p = next++;
                        fetching.Enqueue((p, FetchWithRetryAsync(part.Scheme, state, run.FromDate, run.ToDate, p, retryDelays, onRetry, stop.Token)));
                    }

                    if (fetching.Count == 0)
                    {
                        throw new NsdcApiException($"{name}: more than {settings.MaxPages} pages; stopped (NsdcApi:MaxPages).", false);
                    }

                    (int page, Task<NsdcPage> fetch) = fetching.Dequeue();
                    NsdcPage result = await fetch;
                    if (result.TotalPages > 0)
                    {
                        totalPages = result.TotalPages;
                    }

                    if (totalPages > maxPages)
                    {
                        throw new NsdcApiException($"{name}: NSDC reports {totalPages} pages, more than {settings.MaxPages}; stopped (NsdcApi:MaxPages).", false);
                    }

                    int skipped = 0;
                    int repeats = 0;
                    foreach (NsdcRecord record in result.Records)
                    {
                        string? candidateId = Cut(CandidateValues.Clean(record.CandidateId), 100);
                        if (candidateId is null)
                        {
                            skipped++;
                            continue;
                        }

                        string batchId = Cut(CandidateValues.Clean(record.BatchId), 100) ?? "";
                        if (!batch.TryAdd(Key(candidateId, batchId), Build(record, part.Scheme, candidateId, batchId)))
                        {
                            repeats++;
                        }
                    }

                    bool lastPage = result.Records.Count == 0
                        || (totalPages > 0 ? page >= totalPages : result.Records.Count < pageSize);
                    List<NsdcCandidate>? rows = null;
                    if (batch.Count >= batchSize || lastPage)
                    {
                        rows = batch.Values.ToList();
                        batch.Clear();
                    }

                    bool first = firstFetch;
                    firstFetch = false;
                    await InGateAsync(async () =>
                    {
                        if (first)
                        {
                            run.TotalReported += result.TotalRecords;
                        }

                        if (result.TotalRecords > 0)
                        {
                            part.TotalReported = result.TotalRecords;
                        }

                        part.PagesFetched++;
                        run.PagesFetched++;
                        part.RecordsReceived += result.Records.Count;
                        run.RecordsReceived += result.Records.Count;
                        part.Skipped += skipped;
                        run.Skipped += skipped;
                        part.Duplicates += repeats;
                        run.Duplicates += repeats;
                        if (rows is not null)
                        {
                            await WriteBatchAsync(run, part, rows, cancellationToken);

                            // Saved: a later run continues after this page. The last page is read again then, so the run
                            // learns the total and that the pages are done.
                            part.NextPage = lastPage ? page : page + 1;
                        }

                        if (Interlocked.Exchange(ref noted, 0) == 1)
                        {
                            // A page arrived: the retry note goes. It was written on another connection, so EF is told to
                            // write the null even though its own copy is already null.
                            part.Error = null;
                            _db.Entry(part).Property(p => p.Error).IsModified = true;
                        }

                        run.HeartbeatAt = DateTime.UtcNow;
                        await _db.SaveChangesAsync(cancellationToken);
                    }, cancellationToken);

                    if (lastPage)
                    {
                        break;
                    }
                }

                await InGateAsync(async () =>
                {
                    // The rows of this part: its scheme, and its state for a state sync (the candidate's own state).
                    IQueryable<NsdcCandidate> ofPart = _db.NsdcCandidates.Where(c => c.Scheme == part.Scheme);
                    if (state is not null)
                    {
                        ofPart = ofPart.Where(c => c.CanState == state);
                    }

                    DateTime passStart = part.PassStartedAt;
                    // A run limited by date asked for only some certificates, so the rows it did not get are not gone.
                    bool dated = run.FromDate is not null;
                    int seen = dated ? 0 : await ofPart.CountAsync(c => c.LastSeenAt >= passStart, cancellationToken);
                    if (dated)
                    {
                        // Nothing to mark.
                    }
                    else if (NsdcSyncSchedule.MayMarkMissing(seen, part.TotalReported, settings.MinShareToMarkMissing))
                    {
                        int marked = await ofPart
                            .Where(c => c.LastSeenAt < passStart && !c.IsMissing)
                            .ExecuteUpdateAsync(s => s.SetProperty(c => c.IsMissing, true), cancellationToken);
                        part.MarkedMissing += marked;
                        run.MarkedMissing += marked;
                    }
                    else if (part.TotalReported > 0)
                    {
                        _logger.LogWarning(
                            "NSDC sync {RunId}: {Part} returned {Received} distinct record(s) of {Total} reported, too few to mark the rest as not seen.",
                            run.Id, name, seen, part.TotalReported);
                    }

                    part.Status = NsdcSyncStatus.Succeeded;
                    part.NextPage = null;
                    part.Error = null;
                    _db.Entry(part).Property(p => p.Error).IsModified = true; // also clears a retry note written elsewhere
                    part.FinishedAt = DateTime.UtcNow;
                    run.HeartbeatAt = part.FinishedAt;
                    await _db.SaveChangesAsync(cancellationToken);
                }, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException) when (halt.IsCancellationRequested)
            {
                // Another part failed, or someone stopped the sync. This one is recorded as not finished with the others.
            }
            catch (Exception ex)
            {
                string error = ex is NsdcApiException ? ex.Message : $"Unexpected error ({ex.GetType().Name}): {ex.Message}";
                if (ex is NsdcApiException)
                {
                    _logger.LogError("NSDC sync {RunId}: {Part} failed: {Error}", run.Id, name, error);
                }
                else
                {
                    _logger.LogError(ex, "NSDC sync {RunId}: {Part} failed with an unexpected error.", run.Id, name);
                }

                part.Status = NsdcSyncStatus.Failed;
                part.Error = Cut(error, 1000);
                part.FinishedAt = DateTime.UtcNow;
                try
                {
                    await InGateAsync(() => _db.SaveChangesAsync(CancellationToken.None), CancellationToken.None);
                }
                catch (Exception saveEx)
                {
                    _logger.LogError(saveEx, "Could not record the failure of {Part} in NSDC sync {RunId}.", name, run.Id);
                }
            }
            finally
            {
                // Pages fetched ahead that are no longer needed.
                stop.Cancel();
                foreach ((_, Task<NsdcPage> fetch) in fetching)
                {
                    try
                    {
                        await fetch;
                    }
                    catch
                    {
                        // Not needed any more.
                    }
                }
            }
        }

        /// <summary>
        /// Copies one batch into dbo.NsdcCandidateStage under its own key and merges it into dbo.NsdcCandidates, in one
        /// transaction, then adds what happened to the part's and the run's counts.
        /// </summary>
        private async Task WriteBatchAsync(NsdcSyncRun run, NsdcSyncPart part, IReadOnlyCollection<NsdcCandidate> rows, CancellationToken cancellationToken)
        {
            if (rows.Count == 0)
            {
                return;
            }

            Guid key = Guid.NewGuid();
            DataTable table = StageTable(key, rows);
            var connection = (SqlConnection)_db.Database.GetDbConnection();
            await _db.Database.OpenConnectionAsync(cancellationToken);
            try
            {
                await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken);
                using (var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.Default, transaction)
                {
                    DestinationTableName = "dbo.NsdcCandidateStage",
                    BulkCopyTimeout = CommandTimeoutSeconds,
                })
                {
                    foreach (DataColumn column in table.Columns)
                    {
                        bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                    }

                    await bulk.WriteToServerAsync(table, cancellationToken);
                }

                await using var merge = new SqlCommand(MergeSql, connection, transaction) { CommandTimeout = CommandTimeoutSeconds };
                merge.Parameters.Add(new SqlParameter("@key", SqlDbType.UniqueIdentifier) { Value = key });
                merge.Parameters.Add(new SqlParameter("@cycle", SqlDbType.Int) { Value = part.CycleRunId });
                merge.Parameters.Add(new SqlParameter("@now", SqlDbType.DateTime2) { Value = DateTime.UtcNow });
                await using (SqlDataReader reader = await merge.ExecuteReaderAsync(cancellationToken))
                {
                    if (await reader.ReadAsync(cancellationToken))
                    {
                        int inserted = reader.GetInt32(0), updated = reader.GetInt32(1), unchanged = reader.GetInt32(2);
                        int repeats = reader.GetInt32(3), returned = reader.GetInt32(4);
                        part.Inserted += inserted;
                        run.Inserted += inserted;
                        part.Updated += updated;
                        run.Updated += updated;
                        part.Unchanged += unchanged;
                        run.Unchanged += unchanged;
                        part.Duplicates += repeats;
                        run.Duplicates += repeats;
                        part.Returned += returned;
                        run.Returned += returned;
                    }
                }

                await transaction.CommitAsync(cancellationToken);
            }
            finally
            {
                await _db.Database.CloseConnectionAsync();
            }
        }

        private static DataTable StageTable(Guid key, IEnumerable<NsdcCandidate> rows)
        {
            var table = new DataTable();
            table.Columns.Add("StageKey", typeof(Guid));
            table.Columns.Add("Scheme", typeof(string));
            table.Columns.Add("CandidateId", typeof(string));
            table.Columns.Add("BatchId", typeof(string));
            foreach (string column in DataColumns)
            {
                table.Columns.Add(column, typeof(string));
            }

            table.Columns.Add("Fingerprint", typeof(byte[]));

            foreach (NsdcCandidate c in rows)
            {
                table.Rows.Add(
                    key, c.Scheme, c.CandidateId, c.BatchId,
                    c.SchemeName, c.SubSchemeName, c.TrainingType, c.TcId, c.TcName, c.TpId, c.TpName, c.TcState, c.TcDistrict,
                    c.QpCode, c.SectorName, c.JobRole, c.TrackBatch, c.BatchStartDate, c.BatchEndDate, c.FirstCertifiedDate,
                    c.CanState, c.CanStateId, c.Gender, c.NameEncrypted, c.PhoneEncrypted,
                    c.Fingerprint);
            }

            return table;
        }

        /// <summary>
        /// The merge of one staged batch, in order: records already received in this pass are counted as repeats and
        /// dropped; then unchanged rows (same fingerprint) only have "last seen" moved on; changed rows are updated;
        /// new ones are added. Returns the counts: added, updated, unchanged, repeated, back again.
        /// </summary>
        private static string BuildMergeSql()
        {
            const string join = "c.CandidateId = s.CandidateId AND c.BatchId = s.BatchId AND c.Scheme = s.Scheme";
            string set = string.Join(", ", DataColumns.Select(col => $"{col} = s.{col}"));
            string cols = string.Join(", ", DataColumns);
            string sCols = string.Join(", ", DataColumns.Select(col => "s." + col));
            return $@"
SET NOCOUNT ON;
DECLARE @dup INT, @ret INT, @unch INT, @upd INT, @ins INT;

SELECT @dup = COUNT(*) FROM dbo.NsdcCandidateStage s JOIN dbo.NsdcCandidates c ON {join}
WHERE s.StageKey = @key AND c.LastSeenRunId = @cycle;

DELETE s FROM dbo.NsdcCandidateStage s JOIN dbo.NsdcCandidates c ON {join}
WHERE s.StageKey = @key AND c.LastSeenRunId = @cycle;

SELECT @ret = COUNT(*) FROM dbo.NsdcCandidateStage s JOIN dbo.NsdcCandidates c ON {join}
WHERE s.StageKey = @key AND c.IsMissing = 1;

UPDATE c SET LastSeenAt = @now, LastSeenRunId = @cycle, IsMissing = 0
FROM dbo.NsdcCandidates c JOIN dbo.NsdcCandidateStage s ON {join}
WHERE s.StageKey = @key AND c.Fingerprint = s.Fingerprint;
SET @unch = @@ROWCOUNT;

UPDATE c SET {set}, Fingerprint = s.Fingerprint, LastChangedAt = @now, LastSeenAt = @now, LastSeenRunId = @cycle, IsMissing = 0
FROM dbo.NsdcCandidates c JOIN dbo.NsdcCandidateStage s ON {join}
WHERE s.StageKey = @key AND c.Fingerprint <> s.Fingerprint;
SET @upd = @@ROWCOUNT;

INSERT dbo.NsdcCandidates (Scheme, CandidateId, BatchId, {cols}, Fingerprint, FirstSeenAt, LastSeenAt, LastChangedAt, LastSeenRunId, IsMissing)
SELECT s.Scheme, s.CandidateId, s.BatchId, {sCols}, s.Fingerprint, @now, @now, @now, @cycle, 0
FROM dbo.NsdcCandidateStage s
WHERE s.StageKey = @key AND NOT EXISTS (SELECT 1 FROM dbo.NsdcCandidates c WHERE {join});
SET @ins = @@ROWCOUNT;

DELETE FROM dbo.NsdcCandidateStage WHERE StageKey = @key;

SELECT @ins, @upd, @unch, @dup, @ret;";
        }

        private async Task<NsdcPage> FetchWithRetryAsync(
            string scheme, string? state, DateOnly? fromDate, DateOnly? toDate, int page, TimeSpan[] retryDelays,
            Func<string, Task> onRetry, CancellationToken cancellationToken)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    return await _api.FetchPageAsync(scheme, state, fromDate, toDate, page, cancellationToken);
                }
                catch (NsdcApiException ex) when (ex.Retryable && attempt < retryDelays.Length)
                {
                    int seconds = (int)retryDelays[attempt].TotalSeconds;
                    _logger.LogWarning("NSDC {Scheme} {State} page {Page} failed ({Error}); trying again in {Seconds} s.",
                        scheme, state ?? "(every state)", page, ex.Message, seconds);
                    await onRetry($"{ex.Message} Trying again in {seconds} s (try {attempt + 2} of {retryDelays.Length + 1}).");
                    await Task.Delay(retryDelays[attempt], cancellationToken);
                }
            }
        }

        /// <summary>
        /// Shows on the sync page, next to "Running", why a part is waiting (NSDC slow or failing, trying again). Written
        /// on its own connection, as the fetch runs beside the part's database work. Cleared when the next page is saved.
        /// </summary>
        private async Task NoteAsync(int runId, string scheme, string state, string note)
        {
            try
            {
                string text = Cut(note, 1000)!;
                await using AsyncServiceScope scope = _services.CreateAsyncScope();
                SidhContext db = scope.ServiceProvider.GetRequiredService<SidhContext>();
                await db.NsdcSyncParts
                    .Where(p => p.RunId == runId && p.Scheme == scheme && p.State == state && p.Status == NsdcSyncStatus.Running)
                    .ExecuteUpdateAsync(s => s.SetProperty(p => p.Error, text), CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Could not show the retry of NSDC sync {RunId} {Scheme} {State} on the sync page.", runId, scheme, state);
            }
        }

        /// <summary>One record as it is stored: values cleaned and cut to the column sizes, name and phone encrypted.</summary>
        private NsdcCandidate Build(NsdcRecord r, string scheme, string candidateId, string batchId) => new()
        {
            Scheme = scheme,
            CandidateId = candidateId,
            BatchId = batchId,
            SchemeName = Cut(CandidateValues.Clean(r.SchemeName), 400),
            SubSchemeName = Cut(CandidateValues.Clean(r.SubSchemeName), 400),
            TrainingType = Cut(CandidateValues.Clean(r.TrainingType), 400),
            TcId = Cut(CandidateValues.Clean(r.TcId), 400),
            TcName = Cut(CandidateValues.Clean(r.TcName), 400),
            TpId = Cut(CandidateValues.Clean(r.TpId), 400),
            TpName = Cut(CandidateValues.Clean(r.TpName), 400),
            TcState = Cut(CandidateValues.Clean(r.TcState), 400),
            TcDistrict = Cut(CandidateValues.Clean(r.TcDistrict), 400),
            QpCode = Cut(CandidateValues.Clean(r.QpCode), 400),
            SectorName = Cut(CandidateValues.Clean(r.SectorName), 400),
            JobRole = Cut(CandidateValues.Clean(r.JobRole), 400),
            TrackBatch = Cut(CandidateValues.Clean(r.TrackBatch), 400),
            BatchStartDate = Cut(CandidateValues.Clean(r.BatchStartDate), 50),
            BatchEndDate = Cut(CandidateValues.Clean(r.BatchEndDate), 50),
            FirstCertifiedDate = Cut(CandidateValues.Clean(r.FirstCertifiedDate), 50),
            CanState = Cut(CandidateValues.Clean(r.CanState), 400),
            CanStateId = Cut(CandidateValues.Clean(r.CanStateId), 50),
            Gender = Cut(CandidateValues.Clean(r.Gender), 50),
            NameEncrypted = _protector.Protect(CandidateValues.Clean(r.CandidateName)),
            PhoneEncrypted = _protector.Protect(CandidateValues.Clean(r.Phone)),
            Fingerprint = _protector.Fingerprint(Values(r)),
        };

        /// <summary>Every value of a record, cleaned, in a fixed order: the input of its fingerprint.</summary>
        public static IEnumerable<string?> Values(NsdcRecord r) => new[]
        {
            r.SchemeName, r.SubSchemeName, r.TrainingType, r.TcId, r.TcName, r.TpId, r.TpName, r.TcState, r.TcDistrict,
            r.QpCode, r.SectorName, r.JobRole, r.BatchId, r.TrackBatch, r.BatchStartDate, r.BatchEndDate,
            r.FirstCertifiedDate, r.CandidateId, r.CandidateName, r.CanState, r.CanStateId, r.Gender, r.Phone,
        }.Select(CandidateValues.Clean);

        private static string Key(string candidateId, string batchId) => candidateId + "\u001F" + batchId;

        private static string? Cut(string? value, int max) => value is null || value.Length <= max ? value : value[..max];

        private static DateTime? Utc(DateTime? value) => value is DateTime v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;

        /// <summary>
        /// Row of dbo.Settings that holds the "Automatic sync" switch: the UTC time it was turned on, or blank (or no row)
        /// when it is off. Off is the default.
        /// </summary>
        public const string AutoSyncSettingKey = "NsdcAutoSyncSince";

        /// <summary>Reads a stored switch value: the UTC time it was turned on, or null when off or unreadable.</summary>
        public static DateTime? ParseAutoSyncSince(string? value) =>
            DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime since)
                ? DateTime.SpecifyKind(since, DateTimeKind.Utc)
                : null;

        private async Task<DateTime?> ReadAutoSyncSinceAsync(CancellationToken cancellationToken)
        {
            try
            {
                string? value = await _db.Settings.AsNoTracking()
                    .Where(s => s.SettingKey == AutoSyncSettingKey)
                    .Select(s => s.SettingValue)
                    .FirstOrDefaultAsync(cancellationToken);
                return ParseAutoSyncSince(value);
            }
            catch (SqlException ex)
            {
                _logger.LogWarning(ex, "Could not read the automatic candidate sync switch; treating it as off.");
                return null;
            }
        }

        public async Task<bool> SetAutoSyncAsync(bool enabled, int? userId, CancellationToken cancellationToken = default)
        {
            Setting? row = await _db.Settings.FirstOrDefaultAsync(s => s.SettingKey == AutoSyncSettingKey, cancellationToken);
            if ((ParseAutoSyncSince(row?.SettingValue) is not null) == enabled)
            {
                return false;
            }

            DateTime now = DateTime.UtcNow;
            if (row is null)
            {
                row = new Setting { SettingKey = AutoSyncSettingKey };
                _db.Settings.Add(row);
            }

            row.SettingValue = enabled ? now.ToString("O", CultureInfo.InvariantCulture) : null;
            row.Description = "Automatic (quarterly) NSDC candidate sync; blank means off. Turned "
                + (enabled ? "on" : "off") + " by user " + (userId?.ToString(CultureInfo.InvariantCulture) ?? "unknown")
                + " at " + now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + " UTC. Change it on the Candidate data sync page.";
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }

        public async Task<NsdcSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            NsdcApiSettings settings = _settings.CurrentValue;
            DateTime now = DateTime.UtcNow;
            var dto = new NsdcSyncStatusDto
            {
                MissingSettings = Missing(),
                UsedByApp = _sidh.UsesNsdc,
                ScheduleEnabled = settings.ScheduleEnabled,
                ScheduleText = settings.ScheduleText(),
                DailyEnabled = settings.DailyEnabled,
                DailyAtIst = settings.DailyAt().ToString("HH:mm", CultureInfo.InvariantCulture),
                Schemes = string.Join(", ", settings.CleanSchemes()),
                IncludeMissingCandidates = settings.IncludeMissingCandidates,
                Parallel = Math.Clamp(settings.Parallel, 1, 6),
                TodayIst = TodayIst(now),
                MaxDateRangeMonths = MaxDateRangeMonths,
            };

            DateTime? autoSince = await ReadAutoSyncSinceAsync(cancellationToken);
            dto.AutoSyncEnabled = autoSince is not null;
            dto.AutoSyncSinceUtc = autoSince;
            dto.NextScheduledUtc = settings.ScheduleEnabled && autoSince is not null
                ? NsdcSyncSchedule.NextStartUtc(now, settings.CleanMonths(), settings.ScheduleDay, settings.ScheduleAt())
                : null;
            dto.NextDailyUtc = settings.ScheduleEnabled && settings.DailyEnabled && autoSince is not null
                ? NsdcSyncSchedule.NextDailyStartUtc(now, settings.DailyAt())
                : null;

            try
            {
                List<NsdcSyncRun> runs = await _db.NsdcSyncRuns.AsNoTracking()
                    .OrderByDescending(r => r.Id)
                    .Take(15)
                    .ToListAsync(cancellationToken);
                List<int> runIds = runs.Select(r => r.Id).ToList();
                var partStats = await _db.NsdcSyncParts.AsNoTracking()
                    .Where(p => runIds.Contains(p.RunId))
                    .GroupBy(p => p.RunId)
                    .Select(g => new
                    {
                        RunId = g.Key,
                        Parts = g.Count(),
                        Done = g.Count(p => p.Status == NsdcSyncStatus.Succeeded),
                        Cycle = g.Min(p => p.CycleRunId),
                    })
                    .ToListAsync(cancellationToken);

                // Stored as UTC; marked so, so the page shows them in the viewer's own time.
                dto.Runs = runs.Select(r =>
                {
                    var stats = partStats.FirstOrDefault(s => s.RunId == r.Id);
                    return new NsdcSyncRunDto
                    {
                        Id = r.Id,
                        Status = r.Status,
                        Trigger = r.Trigger,
                        Schemes = r.Schemes,
                        States = SplitStates(r.States).ToList(),
                        FromDate = r.FromDate,
                        ToDate = r.ToDate,
                        CreatedAt = DateTime.SpecifyKind(r.CreatedAt, DateTimeKind.Utc),
                        StartedAt = Utc(r.StartedAt),
                        FinishedAt = Utc(r.FinishedAt),
                        PagesFetched = r.PagesFetched,
                        TotalReported = r.TotalReported,
                        RecordsReceived = r.RecordsReceived,
                        Inserted = r.Inserted,
                        Updated = r.Updated,
                        Unchanged = r.Unchanged,
                        Duplicates = r.Duplicates,
                        Skipped = r.Skipped,
                        MarkedMissing = r.MarkedMissing,
                        Returned = r.Returned,
                        Error = r.Status == NsdcSyncStatus.Running ? null : r.Error,
                        Stopping = r.Status == NsdcSyncStatus.Running && NsdcSyncStop.AskedBy(r.Error) is not null,
                        Parts = stats?.Parts ?? 0,
                        PartsDone = stats?.Done ?? 0,
                        ContinuesRunId = stats is not null && stats.Cycle < r.Id ? stats.Cycle : null,
                    };
                }).ToList();

                // What the next sync of the same kind continues, when the last one stopped part-way not long ago.
                NsdcSyncRunDto? lastFinished = dto.Runs.FirstOrDefault(r => r.FinishedAt is not null && r.StartedAt is not null);
                if (lastFinished is { Status: NsdcSyncStatus.Failed or NsdcSyncStatus.Stopped, FinishedAt: DateTime f, Parts: > 0 }
                    && now - f <= TimeSpan.FromHours(Math.Max(0, settings.ResumeWithinHours))
                    && lastFinished.PartsDone < lastFinished.Parts)
                {
                    string what = lastFinished.FromDate is not null
                        ? $"Syncing certificates of {DatesText(lastFinished.FromDate, lastFinished.ToDate)} again"
                            + (lastFinished.States.Count == 0 ? "" : $" for the same {lastFinished.States.Count} state(s)")
                        : lastFinished.States.Count == 0
                            ? "The next full sync (scheduled, or Sync now)"
                            : $"Syncing the same {lastFinished.States.Count} state(s) again";
                    dto.ResumeNote = $"{what} continues where run {lastFinished.Id} stopped: "
                        + $"{lastFinished.Parts - lastFinished.PartsDone} of {lastFinished.Parts} part(s) left, each from its last saved page.";
                }

                // The counts read the whole table (lakhs of rows), so each sync saves them after it ends and the page uses
                // the ones saved by the last finished sync. Only when those are missing (an older sync, or the counting
                // failed) are they worked out here, once per finished sync.
                // A sync saves its counts a little after it ends (they can take minutes); until then, for up to
                // CountsWait, the page shows the counts of the sync before it.
                // One stopped before it started changed nothing and has no counts.
                NsdcSyncRun? lastEnded = runs.FirstOrDefault(r => r.FinishedAt is not null && r.StartedAt is not null);
                NsdcCounts? counts = ReadCounts(lastEnded?.CountsJson);
                if (counts is null && lastEnded is { FinishedAt: DateTime ended } && now - ended < CountsWait)
                {
                    counts = runs
                        .Where(r => r.Id < lastEnded.Id && r.FinishedAt is not null)
                        .Select(r => ReadCounts(r.CountsJson))
                        .FirstOrDefault(c => c is not null);
                }

                int version = lastEnded?.Id ?? 0;
                counts ??= await _cache.GetOrCreateAsync($"nsdc:sync:counts:{version}", async entry =>
                {
                    entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(1);
                    return await CountAsync(cancellationToken);
                });
                counts ??= new NsdcCounts(new List<NsdcSchemeCountDto>(), 0, new List<NsdcStateCount>());

                dto.PerScheme = counts.PerScheme;
                dto.Rows = counts.PerScheme.Sum(s => s.Rows);
                dto.NotSeen = counts.PerScheme.Sum(s => s.NotSeen);
                dto.Candidates = counts.Candidates;
                dto.TablesExist = true;

                await AddStatesAsync(dto, counts.PerState, cancellationToken);
                await AddDefaultFromDateAsync(dto, cancellationToken);
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                // Invalid object name: Scripts/2026-12-11_NsdcCandidates.sql has not been run yet.
                dto.TablesExist = false;
            }

            return dto;
        }

        /// <summary>
        /// The state table and the states that can be picked: the states found in the synced data (spelled as NSDC spells
        /// them), the app's own state list, and states synced before. Spellings that differ only in case, spaces or
        /// "&amp;"/"and" are one state.
        /// </summary>
        private async Task AddStatesAsync(NsdcSyncStatusDto dto, List<NsdcStateCount> perState, CancellationToken cancellationToken)
        {
            var rows = new Dictionary<string, NsdcStateRowDto>(StringComparer.Ordinal);
            var unknown = new NsdcStateRowDto { State = "" };
            foreach (NsdcStateCount count in perState.OrderByDescending(c => c.Rows))
            {
                string key = StateKey(count.State);
                NsdcStateRowDto row = key.Length == 0
                    ? unknown
                    : rows.TryGetValue(key, out NsdcStateRowDto? found) ? found : rows[key] = new NsdcStateRowDto { State = CleanState(count.State) };
                row.Rows += count.Rows;
                row.Candidates += count.Candidates;
                row.NotSeen += count.NotSeen;
            }

            List<string> appStates;
            try
            {
                appStates = await _db.States.AsNoTracking().Where(s => s.IsActive).Select(s => s.StateName).ToListAsync(cancellationToken);
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                appStates = new List<string>(); // no state list in this database
            }

            // Syncs of states by date do not count: they fetch only some certificates of the state.
            var stateParts = await _db.NsdcSyncParts.AsNoTracking()
                .Where(p => p.State != "" && _db.NsdcSyncRuns.Any(r => r.Id == p.RunId && r.FromDate == null))
                .OrderByDescending(p => p.RunId)
                .Take(5000)
                .Select(p => new { p.RunId, p.State, p.Status, p.FinishedAt, p.TotalReported, p.Error })
                .ToListAsync(cancellationToken);

            foreach (string name in appStates.Concat(stateParts.Select(p => p.State)))
            {
                string key = StateKey(name);
                if (key.Length > 0 && !rows.ContainsKey(key))
                {
                    rows[key] = new NsdcStateRowDto { State = CleanState(name) };
                }
            }

            // The last complete full sync covers every state.
            var lastFull = await _db.NsdcSyncRuns.AsNoTracking()
                .Where(r => r.States == null && r.FromDate == null && r.Status == NsdcSyncStatus.Succeeded)
                .OrderByDescending(r => r.Id)
                .Select(r => new { r.Id, r.FinishedAt })
                .FirstOrDefaultAsync(cancellationToken);

            // Syncs of single states: per run and state, done when every scheme of it finished.
            var attempts = stateParts
                .GroupBy(p => (p.RunId, Key: StateKey(p.State)))
                .Select(g => new
                {
                    g.Key.RunId,
                    g.Key.Key,
                    Done = g.All(p => p.Status == NsdcSyncStatus.Succeeded),
                    Running = g.Any(p => p.Status is NsdcSyncStatus.Running or NsdcSyncStatus.Pending),
                    FinishedAt = g.Max(p => p.FinishedAt),
                    Total = g.Sum(p => p.TotalReported),
                    Error = g.Select(p => p.Error).FirstOrDefault(e => e is not null),
                })
                .ToList();

            foreach ((string key, NsdcStateRowDto row) in rows)
            {
                if (lastFull is not null)
                {
                    row.LastSyncedAt = Utc(lastFull.FinishedAt);
                    row.LastSyncedBy = "Full";
                    row.LastSyncedRunId = lastFull.Id;
                }

                var lastDone = attempts.Where(a => a.Key == key && a.Done).OrderByDescending(a => a.RunId).FirstOrDefault();
                if (lastDone is not null && lastDone.RunId > (lastFull?.Id ?? 0))
                {
                    row.LastSyncedAt = Utc(lastDone.FinishedAt);
                    row.LastSyncedBy = "State";
                    row.LastSyncedRunId = lastDone.RunId;
                }

                // The latest sync of this state on its own, when it is newer than the last complete full sync.
                var last = attempts.Where(a => a.Key == key).OrderByDescending(a => a.RunId).FirstOrDefault();
                if (last is not null && last.RunId > (lastFull?.Id ?? 0))
                {
                    row.LastAttemptAt = Utc(last.FinishedAt);
                    row.LastAttemptStatus = last.Done ? NsdcSyncStatus.Succeeded : last.Running ? NsdcSyncStatus.Running : NsdcSyncStatus.Failed;
                    row.LastAttemptError = last.Done ? null : last.Error;
                    row.LastAttemptEmpty = last.Done && last.Total == 0;
                }
            }

            dto.PerState = rows.Values.OrderBy(r => r.State, StringComparer.Ordinal).ToList();
            if (unknown.Rows > 0)
            {
                dto.PerState.Add(unknown);
            }

            dto.StateOptions = rows.Values.Select(r => r.State).OrderBy(s => s, StringComparer.Ordinal).ToList();
        }

        /// <summary>
        /// The default From date of "Sync by date": the Indian date on which the last complete full sync began (when it
        /// continued an earlier run, the date that run began), so certificates issued since then are fetched. The day
        /// itself is included: certificates issued that day may have come after the sync read them.
        /// </summary>
        private async Task AddDefaultFromDateAsync(NsdcSyncStatusDto dto, CancellationToken cancellationToken)
        {
            var lastFull = await _db.NsdcSyncRuns.AsNoTracking()
                .Where(r => r.States == null && r.FromDate == null && r.Status == NsdcSyncStatus.Succeeded)
                .OrderByDescending(r => r.Id)
                .Select(r => new { r.Id, r.StartedAt, r.CreatedAt })
                .FirstOrDefaultAsync(cancellationToken);
            if (lastFull is null)
            {
                return;
            }

            DateTime? passStart = await _db.NsdcSyncParts.AsNoTracking()
                .Where(p => p.RunId == lastFull.Id)
                .MinAsync(p => (DateTime?)p.PassStartedAt, cancellationToken);
            DateTime began = passStart ?? lastFull.StartedAt ?? lastFull.CreatedAt;
            dto.LastFullSyncStartedUtc = DateTime.SpecifyKind(began, DateTimeKind.Utc);
            dto.DefaultFromDate = TodayIst(began);
        }

        /// <summary>Rows, candidates and "not seen" rows per scheme and per state. Reads the whole table.</summary>
        private async Task<NsdcCounts> CountAsync(CancellationToken cancellationToken)
        {
            List<NsdcSchemeCountDto> perScheme = await _db.NsdcCandidates.AsNoTracking()
                .GroupBy(c => c.Scheme)
                .Select(g => new NsdcSchemeCountDto
                {
                    Scheme = g.Key,
                    Rows = g.Count(),
                    Candidates = g.Select(c => c.CandidateId).Distinct().Count(),
                    NotSeen = g.Count(c => c.IsMissing),
                })
                .OrderBy(s => s.Scheme)
                .ToListAsync(cancellationToken);
            int candidates = perScheme.Count == 0 ? 0 : await _db.NsdcCandidates.Select(c => c.CandidateId).Distinct().CountAsync(cancellationToken);
            List<NsdcStateCount> perState = perScheme.Count == 0
                ? new List<NsdcStateCount>()
                : await _db.NsdcCandidates.AsNoTracking()
                    .GroupBy(c => c.CanState)
                    .Select(g => new NsdcStateCount
                    {
                        State = g.Key,
                        Rows = g.Count(),
                        Candidates = g.Select(c => c.CandidateId).Distinct().Count(),
                        NotSeen = g.Count(c => c.IsMissing),
                    })
                    .ToListAsync(cancellationToken);
            return new NsdcCounts(perScheme, candidates, perState);
        }

        /// <summary>Counts saved by a sync; null when there are none or they cannot be read.</summary>
        private static NsdcCounts? ReadCounts(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            try
            {
                return JsonSerializer.Deserialize<NsdcCounts>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private sealed record NsdcCounts(List<NsdcSchemeCountDto> PerScheme, int Candidates, List<NsdcStateCount> PerState);

        private sealed class NsdcStateCount
        {
            public string? State { get; set; }
            public int Rows { get; set; }
            public int Candidates { get; set; }
            public int NotSeen { get; set; }
        }
    }
}
