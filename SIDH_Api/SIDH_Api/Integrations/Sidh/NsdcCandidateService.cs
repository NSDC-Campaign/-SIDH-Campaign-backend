using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Nsdc;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>What one read of dbo.NsdcCandidates kept and skipped. Counts only: no names or numbers.</summary>
    public sealed class NsdcCandidateStats
    {
        public int Rows { get; set; }
        public int Kept { get; set; }

        /// <summary>Rows left out because the API no longer returns them (only when IncludeMissingCandidates is false).</summary>
        public int MissingLeftOut { get; set; }

        /// <summary>Further batches of a candidate already kept (one candidate, one entry).</summary>
        public int OtherBatches { get; set; }

        public int BadPhone { get; set; }

        /// <summary>Rows whose encrypted name or phone could not be decrypted (wrong or changed key).</summary>
        public int Unreadable { get; set; }

        public int BadDate { get; set; }

        /// <summary>State names (not personal data) that match no active state, with how many candidates carry each.</summary>
        public Dictionary<string, int> UnmatchedStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Turns synced rows into candidates, one row at a time, so the whole table never has to be held as rows. One
    /// candidate per candidateId: when a candidate is in several batches, the row used is one the API still returns, then
    /// the latest first certification date, then the row stored last. Values that repeat across lakhs of candidates
    /// (state, district, job role, centre, partner, gender) are held once and shared, which keeps the list small.
    /// </summary>
    public sealed class NsdcCandidateCollector
    {
        private sealed class Entry
        {
            public required SidhCandidate Candidate { get; init; }
            public bool IsMissing { get; init; }
            public DateOnly? Certified { get; init; }
            public long Id { get; init; }
            public bool Unreadable { get; init; }
            public bool BadPhone { get; init; }
            public bool BadDate { get; init; }
            public string? UnmatchedState { get; init; }
        }

        private readonly Dictionary<string, (string Name, int Id)> _states;
        private readonly Func<string?, string?> _reveal;
        private readonly bool _includeMissing;
        private readonly NsdcCandidateStats _stats;
        private readonly List<Entry> _entries = new();
        private readonly Dictionary<string, int> _index = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _shared = new(StringComparer.Ordinal);

        public NsdcCandidateCollector(
            IReadOnlyDictionary<string, int> stateIdByName, Func<string?, string?> reveal, bool includeMissing, NsdcCandidateStats stats)
        {
            _states = CandidateImportMapper.StateIndex(stateIdByName);
            _reveal = reveal;
            _includeMissing = includeMissing;
            _stats = stats;
        }

        public void Add(NsdcCandidate row)
        {
            _stats.Rows++;
            if (row.IsMissing && !_includeMissing)
            {
                _stats.MissingLeftOut++;
                return;
            }

            DateOnly? certified = CandidateImportMapper.Date(row.FirstCertifiedDate);
            if (_index.TryGetValue(row.CandidateId, out int at))
            {
                _stats.OtherBatches++;
                if (Better(row.IsMissing, certified, row.Id, _entries[at]))
                {
                    _entries[at] = Build(row, certified);
                }

                return;
            }

            _index.Add(row.CandidateId, _entries.Count);
            _entries.Add(Build(row, certified));
        }

        /// <summary>The candidates in the order first seen, with the counts filled in.</summary>
        public List<SidhCandidate> Finish()
        {
            var result = new List<SidhCandidate>(_entries.Count);
            foreach (Entry e in _entries)
            {
                if (e.Unreadable) _stats.Unreadable++;
                if (e.BadPhone) _stats.BadPhone++;
                if (e.BadDate) _stats.BadDate++;
                if (e.UnmatchedState is string state)
                {
                    _stats.UnmatchedStates[state] = _stats.UnmatchedStates.GetValueOrDefault(state) + 1;
                }

                result.Add(e.Candidate);
            }

            _stats.Kept = result.Count;
            _entries.Clear();
            _index.Clear();
            _shared.Clear();
            return result;
        }

        private static bool Better(bool isMissing, DateOnly? certified, long id, Entry current)
        {
            if (isMissing != current.IsMissing)
            {
                return !isMissing;
            }

            if (certified != current.Certified)
            {
                return (certified ?? DateOnly.MinValue) > (current.Certified ?? DateOnly.MinValue);
            }

            return id > current.Id;
        }

        private string? Shared(string? value)
        {
            if (value is null)
            {
                return null;
            }

            if (_shared.TryGetValue(value, out string? held))
            {
                return held;
            }

            _shared[value] = value;
            return value;
        }

        private Entry Build(NsdcCandidate row, DateOnly? certified)
        {
            string? name = _reveal(row.NameEncrypted);
            string? rawPhone = _reveal(row.PhoneEncrypted);
            bool unreadable = (row.NameEncrypted is not null && name is null) || (row.PhoneEncrypted is not null && rawPhone is null);
            string? phone = CandidateImportMapper.Phone(rawPhone);

            string? rawState = CandidateImportMapper.Clean(row.CanState) ?? CandidateImportMapper.Clean(row.TcState);
            string? stateName = Shared(rawState);
            int? stateId = null;
            string? unmatched = null;
            if (rawState is not null)
            {
                if (CandidateImportMapper.MatchState(_states, rawState) is (string Name, int Id) match)
                {
                    stateName = match.Name;
                    stateId = match.Id;
                }
                else
                {
                    unmatched = stateName;
                }
            }

            return new Entry
            {
                Candidate = new SidhCandidate
                {
                    ReferenceId = row.CandidateId,
                    FullName = CandidateImportMapper.Clean(name),
                    MobileNumber = phone,
                    Gender = Shared(row.Gender),
                    State = stateName,
                    StateId = stateId,
                    District = Shared(row.TcDistrict),
                    Course = Shared(row.JobRole),
                    CertificationDate = certified,
                    TrainingPartner = Shared(row.TpName),
                    TrainingPartnerId = int.TryParse(row.TpId, out int tp) ? tp : null,
                    TrainingCentre = Shared(row.TcName),
                    TrainingCentreId = int.TryParse(row.TcId, out int tc) ? tc : null,
                    // NSDC holds no preferred language: the state's language is used (see CandidateLanguage).
                    LanguagePreference = null,
                },
                IsMissing = row.IsMissing,
                Certified = certified,
                Id = row.Id,
                Unreadable = unreadable,
                BadPhone = phone is null && rawPhone is not null,
                BadDate = certified is null && row.FirstCertifiedDate is not null,
                UnmatchedState = unmatched,
            };
        }
    }

    /// <summary>Turns synced rows into candidates. Pure, so it can be tested without a database.</summary>
    public static class NsdcCandidateMapper
    {
        /// <summary>See <see cref="NsdcCandidateCollector"/>. The reference ID is the candidateId; the state is the
        /// candidate's own state (canState), or the centre's when that is empty.</summary>
        public static IReadOnlyList<SidhCandidate> Map(
            IEnumerable<NsdcCandidate> rows,
            IReadOnlyDictionary<string, int> stateIdByName,
            Func<string?, string?> reveal,
            bool includeMissing,
            NsdcCandidateStats stats)
        {
            var collector = new NsdcCandidateCollector(stateIdByName, reveal, includeMissing, stats);
            foreach (NsdcCandidate row in rows)
            {
                collector.Add(row);
            }

            return collector.Finish();
        }
    }

    /// <summary>
    /// The candidate list read from dbo.NsdcCandidates, held for the life of the app (a singleton) and replaced only
    /// when a sync has finished since it was read. The data changes only when a sync runs (once a quarter, or on
    /// "Sync now"), so there is no point re-reading lakhs of rows on a timer.
    /// </summary>
    public sealed class NsdcCandidateStore
    {
        public sealed record Snapshot(int Version, IReadOnlyList<SidhCandidate> All, IReadOnlyDictionary<string, SidhCandidate> ById);

        /// <summary>Guards <see cref="Loading"/>, so only one check-and-read runs at a time.</summary>
        public object Gate { get; } = new();

        /// <summary>
        /// The check-and-read running in the background, if any. Requests never wait for it while a list is held: they
        /// keep using the current one, which is replaced when the read finishes.
        /// </summary>
        public Task? Loading { get; set; }

        public volatile Snapshot? Current;

        /// <summary>When the database was last asked whether a sync has finished since <see cref="Current"/> was read.</summary>
        public DateTime CheckedAtUtc { get; set; }

        /// <summary>True when the last check or read failed (the database could not be read).</summary>
        public bool LastReadFailed { get; set; }
    }

    /// <summary>
    /// Candidates from dbo.NsdcCandidates (filled by NsdcSyncService), used when Sidh:Source is "Nsdc". The table is
    /// read into memory once (names and phone numbers are decrypted only into that copy) and read again only when a
    /// sync has finished since: at most once a minute a tiny query asks for the latest finished sync. Every API server
    /// does this, so all of them move to new data within about a minute of a sync. The result is logged as counts.
    /// Changes to dbo.States (state names and languages) are picked up at the next read: after a sync, or a restart.
    /// <para>
    /// The check and the read run in the background (in their own scope), so no request waits for them. Right after a
    /// start, before the first read has finished, list requests get <see cref="CandidatesLoadingException"/> (HTTP 503,
    /// "still loading") after a few seconds instead of waiting minutes, and a single candidate (a form link) is read
    /// straight from the table.
    /// </para>
    /// </summary>
    public sealed class NsdcCandidateService : ISidhCandidateService
    {
        private static readonly TimeSpan CheckEvery = TimeSpan.FromMinutes(1);

        /// <summary>How long a request waits for the first read after a start before it is told the list is loading.</summary>
        public static readonly TimeSpan WarmUpWait = TimeSpan.FromSeconds(5);

        private readonly SidhContext _db;
        private readonly IStateService _states;
        private readonly NsdcCandidateStore _store;
        private readonly ICandidateDataProtector _protector;
        private readonly NsdcApiSettings _nsdc;
        private readonly IServiceScopeFactory _scopes;
        private readonly CancellationToken _stopping;
        private readonly ILogger<NsdcCandidateService> _logger;

        public NsdcCandidateService(
            SidhContext db,
            IStateService states,
            NsdcCandidateStore store,
            ICandidateDataProtector protector,
            IOptions<NsdcApiSettings> nsdc,
            IServiceScopeFactory scopes,
            ILogger<NsdcCandidateService> logger,
            IHostApplicationLifetime? lifetime = null)
        {
            _db = db;
            _states = states;
            _store = store;
            _protector = protector;
            _nsdc = nsdc.Value;
            _scopes = scopes;
            _stopping = lifetime?.ApplicationStopping ?? CancellationToken.None;
            _logger = logger;
        }

        public async Task<IReadOnlyList<SidhCandidate>> GetCandidatesAsync(CancellationToken cancellationToken = default) =>
            (await SnapshotAsync(force: false, cancellationToken)).All;

        public Task RefreshAsync(CancellationToken cancellationToken = default) => SnapshotAsync(force: true, cancellationToken);

        public async Task<IReadOnlyList<SidhCandidate>> GetCandidatesInStatesAsync(
            IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SidhCandidate> all = await GetCandidatesAsync(cancellationToken);
            var states = (stateIds ?? Array.Empty<int>()).Where(s => s > 0).ToHashSet();
            return states.Count == 0
                ? all
                : all.Where(c => c.StateId is int s && states.Contains(s)).ToList();
        }

        public async Task<int> CountAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SidhCandidate> all = await GetCandidatesAsync(cancellationToken);
            var states = (stateIds ?? Array.Empty<int>()).Where(s => s > 0).ToHashSet();
            return states.Count == 0 ? all.Count : all.Count(c => c.StateId is int s && states.Contains(s));
        }

        public async Task<SidhCandidate?> GetCandidateByReferenceIdAsync(string referenceId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(referenceId))
            {
                return null;
            }

            string id = referenceId.Trim();
            if (_store.Current is null)
            {
                // Still loading after a start: this one candidate (a form link, say) is read straight from the table, so
                // the candidate does not wait for the whole list.
                StartLoading();
                return await ReadOneAsync(id, cancellationToken);
            }

            NsdcCandidateStore.Snapshot snapshot = await SnapshotAsync(force: false, cancellationToken);
            return snapshot.ById.GetValueOrDefault(id);
        }

        public async Task<IReadOnlyDictionary<string, SidhCandidate>> FindAsync(
            IReadOnlyCollection<string> referenceIds, CancellationToken cancellationToken = default)
        {
            NsdcCandidateStore.Snapshot snapshot = await SnapshotAsync(force: false, cancellationToken);
            var found = new Dictionary<string, SidhCandidate>(referenceIds.Count, StringComparer.OrdinalIgnoreCase);
            foreach (string id in referenceIds)
            {
                if (snapshot.ById.TryGetValue(id, out SidhCandidate? candidate))
                {
                    found[id] = candidate;
                }
            }

            return found;
        }

        private async Task<NsdcCandidateStore.Snapshot> SnapshotAsync(bool force, CancellationToken cancellationToken)
        {
            NsdcCandidateStore.Snapshot? held = _store.Current;
            if (!force && held is not null && DateTime.UtcNow - _store.CheckedAtUtc < CheckEvery)
            {
                return held;
            }

            (Task loading, bool started) = StartLoading();

            // A request never waits for a newer list: the check (and a read, if a sync has finished) runs in the
            // background, and the list held now is used until it is replaced.
            if (!force && held is not null)
            {
                return held;
            }

            if (force)
            {
                // The background refresher, or the end of a sync: wait, and make sure the check began after the call (a
                // check already running may have started before the sync finished).
                await loading.WaitAsync(cancellationToken);
                if (!started)
                {
                    await StartLoading().Task.WaitAsync(cancellationToken);
                }

                return _store.Current ?? throw new CandidatesLoadingException(_store.LastReadFailed);
            }

            // Nothing held yet (just after a start): wait a few seconds, then say the list is loading rather than keep
            // the request waiting for minutes.
            try
            {
                await loading.WaitAsync(WarmUpWait, cancellationToken);
            }
            catch (TimeoutException)
            {
                throw new CandidatesLoadingException();
            }

            return _store.Current ?? throw new CandidatesLoadingException(_store.LastReadFailed);
        }

        /// <summary>Starts the background check-and-read, or returns the one already running.</summary>
        private (Task Task, bool Started) StartLoading()
        {
            lock (_store.Gate)
            {
                if (_store.Loading is { IsCompleted: false } running)
                {
                    return (running, false);
                }

                IServiceScopeFactory scopes = _scopes;
                CancellationToken stopping = _stopping;
                Task task = Task.Run(() => LoadInOwnScopeAsync(scopes, stopping));
                _store.Loading = task;
                return (task, true);
            }
        }

        /// <summary>Runs the check-and-read with its own database context: the request that started it may end first.</summary>
        private static async Task LoadInOwnScopeAsync(IServiceScopeFactory scopes, CancellationToken stopping)
        {
            await using AsyncServiceScope scope = scopes.CreateAsyncScope();
            await ActivatorUtilities.CreateInstance<NsdcCandidateService>(scope.ServiceProvider).CheckAndReadAsync(stopping);
        }

        /// <summary>
        /// Asks for the latest finished sync and reads the table again when it is newer than the list held. Never throws:
        /// a failure is logged and the list held (if any) stays in use; the next check is a minute later.
        /// </summary>
        private async Task CheckAndReadAsync(CancellationToken cancellationToken)
        {
            NsdcCandidateStore.Snapshot? held = _store.Current;
            try
            {
                int? version;
                try
                {
                    version = await _db.NsdcSyncRuns.AsNoTracking()
                        .Where(r => r.FinishedAt != null)
                        .MaxAsync(r => (int?)r.Id, cancellationToken) ?? 0;
                }
                catch (SqlException ex) when (ex.Number == 208)
                {
                    _logger.LogWarning("Sidh:Source is Nsdc but the NSDC tables do not exist yet (run Scripts/2026-12-11_NsdcCandidates.sql). No candidates.");
                    version = null;
                }

                if (version is null)
                {
                    held = new NsdcCandidateStore.Snapshot(-1, Array.Empty<SidhCandidate>(),
                        new Dictionary<string, SidhCandidate>(StringComparer.OrdinalIgnoreCase));
                }
                else if (held is null || held.Version != version.Value)
                {
                    held = await ReadAsync(version.Value, cancellationToken);
                }

                _store.Current = held;
                _store.LastReadFailed = false;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The API is shutting down.
            }
            catch (Exception ex)
            {
                _store.LastReadFailed = true;
                if (held is null)
                {
                    _logger.LogError(ex, "Reading the candidate list from dbo.NsdcCandidates failed; it is tried again with the next request.");
                }
                else
                {
                    _logger.LogWarning(ex, "Could not check for a newer NSDC sync; using the candidate list already held.");
                }
            }
            finally
            {
                _store.CheckedAtUtc = DateTime.UtcNow;
            }
        }

        /// <summary>One candidate straight from the table (an index seek on CandidateId), the same way the list is built.</summary>
        private async Task<SidhCandidate?> ReadOneAsync(string referenceId, CancellationToken cancellationToken)
        {
            try
            {
                IReadOnlyDictionary<string, int> stateIds = await _states.GetStateIdMapAsync(cancellationToken);
                var collector = new NsdcCandidateCollector(stateIds, _protector.Reveal, _nsdc.IncludeMissingCandidates, new NsdcCandidateStats());
                List<NsdcCandidate> rows = await Lean(_db.NsdcCandidates.AsNoTracking().Where(r => r.CandidateId == referenceId))
                    .ToListAsync(cancellationToken);
                foreach (NsdcCandidate row in rows)
                {
                    collector.Add(row);
                }

                return collector.Finish().FirstOrDefault();
            }
            catch (SqlException ex) when (ex.Number == 208)
            {
                return null;
            }
        }

        /// <summary>Only the columns a candidate needs.</summary>
        private static IQueryable<NsdcCandidate> Lean(IQueryable<NsdcCandidate> rows) =>
            rows.Select(r => new NsdcCandidate
            {
                Id = r.Id,
                CandidateId = r.CandidateId,
                IsMissing = r.IsMissing,
                FirstCertifiedDate = r.FirstCertifiedDate,
                NameEncrypted = r.NameEncrypted,
                PhoneEncrypted = r.PhoneEncrypted,
                Gender = r.Gender,
                CanState = r.CanState,
                TcState = r.TcState,
                TcDistrict = r.TcDistrict,
                JobRole = r.JobRole,
                TpName = r.TpName,
                TpId = r.TpId,
                TcName = r.TcName,
                TcId = r.TcId,
            });

        private async Task<NsdcCandidateStore.Snapshot> ReadAsync(int version, CancellationToken cancellationToken)
        {
            var timer = Stopwatch.StartNew();
            if (!_protector.IsConfigured)
            {
                _logger.LogError("Candidates:EncryptionKey is not set, so candidate names and phone numbers cannot be read. Nobody can be contacted until it is set.");
            }

            IReadOnlyDictionary<string, int> stateIds = await _states.GetStateIdMapAsync(cancellationToken);
            var stats = new NsdcCandidateStats();
            var collector = new NsdcCandidateCollector(stateIds, _protector.Reveal, _nsdc.IncludeMissingCandidates, stats);

            // Only the columns a candidate needs, streamed: the rows are never all held at once.
            IAsyncEnumerable<NsdcCandidate> rows = Lean(_db.NsdcCandidates.AsNoTracking().OrderBy(r => r.Id)).AsAsyncEnumerable();
            await foreach (NsdcCandidate row in rows.WithCancellation(cancellationToken))
            {
                collector.Add(row);
            }

            List<SidhCandidate> candidates = collector.Finish();
            var byId = new Dictionary<string, SidhCandidate>(candidates.Count, StringComparer.OrdinalIgnoreCase);
            foreach (SidhCandidate c in candidates)
            {
                byId[c.ReferenceId] = c;
            }

            _logger.LogInformation(
                "Read {Kept} candidate(s) from dbo.NsdcCandidates in {Ms} ms (after sync {Version}): {Rows} row(s), {OtherBatches} further "
                + "batch(es) of the same candidates, {Missing} no longer returned by NSDC and left out, {BadPhone} with a phone that is not a "
                + "valid mobile number (not sent to), {Unreadable} that could not be decrypted, {BadDate} with an unreadable certification date.",
                stats.Kept, timer.ElapsedMilliseconds, version, stats.Rows, stats.OtherBatches, stats.MissingLeftOut, stats.BadPhone,
                stats.Unreadable, stats.BadDate);

            if (stats.Unreadable > 0)
            {
                _logger.LogError(
                    "{Count} candidate(s) in dbo.NsdcCandidates could not be decrypted. Candidates:EncryptionKey may have changed; "
                    + "the next sync writes them again under the current key.", stats.Unreadable);
            }

            if (stats.UnmatchedStates.Count > 0)
            {
                _logger.LogWarning(
                    "State names from NSDC that match no active state (these candidates have no state language and are left out of "
                    + "campaigns that target states): {States}",
                    string.Join("; ", stats.UnmatchedStates.OrderByDescending(s => s.Value).Take(20).Select(s => $"{s.Key} ({s.Value})")));
            }

            return new NsdcCandidateStore.Snapshot(version, candidates, byId);
        }
    }
}
