using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// Candidates from dbo.CandidateImport (a client file loaded into the database), used instead of the SIDH API when
    /// Sidh:Source is "Database". The whole table is read once and held for Sidh:CacheSeconds, the same as the API list,
    /// so the rest of the application works unchanged; the background refresher reads it again before it runs out.
    /// The rows are cleaned on the way in (see <see cref="CandidateImportMapper"/>) and the result is logged as counts.
    /// </summary>
    public sealed class DatabaseCandidateService : ISidhCandidateService
    {
        private const string CacheKey = "sidh:db:candidates";

        // One read at a time per process: requests that arrive together wait for the one read.
        private static readonly SemaphoreSlim ReadLock = new(1, 1);

        private readonly SidhContext _db;
        private readonly IStateService _states;
        private readonly IMemoryCache _cache;
        private readonly SidhSettings _settings;
        private readonly ILogger<DatabaseCandidateService> _logger;

        public DatabaseCandidateService(
            SidhContext db, IStateService states, IMemoryCache cache, IOptions<SidhSettings> settings, ILogger<DatabaseCandidateService> logger)
        {
            _db = db;
            _states = states;
            _cache = cache;
            _settings = settings.Value;
            _logger = logger;
        }

        public async Task<IReadOnlyList<SidhCandidate>> GetCandidatesAsync(CancellationToken cancellationToken = default)
        {
            if (_cache.TryGetValue(CacheKey, out IReadOnlyList<SidhCandidate>? cached) && cached is not null)
            {
                return cached;
            }

            await ReadLock.WaitAsync(cancellationToken);
            try
            {
                if (_cache.TryGetValue(CacheKey, out cached) && cached is not null)
                {
                    return cached;
                }

                return Remember(await ReadAsync(cancellationToken));
            }
            finally
            {
                ReadLock.Release();
            }
        }

        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            await ReadLock.WaitAsync(cancellationToken);
            try
            {
                Remember(await ReadAsync(cancellationToken));
            }
            finally
            {
                ReadLock.Release();
            }
        }

        public async Task<IReadOnlyList<SidhCandidate>> GetCandidatesInStatesAsync(
            IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<SidhCandidate> all = await GetCandidatesAsync(cancellationToken);
            int[] states = (stateIds ?? Array.Empty<int>()).Where(s => s > 0).Distinct().ToArray();
            return states.Length == 0
                ? all
                : all.Where(c => c.StateId is int s && states.Contains(s)).ToList();
        }

        public async Task<int> CountAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default) =>
            (await GetCandidatesInStatesAsync(stateIds, cancellationToken)).Count;

        public async Task<SidhCandidate?> GetCandidateByReferenceIdAsync(string referenceId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(referenceId))
            {
                return null;
            }

            string id = referenceId.Trim();
            IReadOnlyList<SidhCandidate> all = await GetCandidatesAsync(cancellationToken);
            return all.FirstOrDefault(c => string.Equals(c.ReferenceId, id, StringComparison.OrdinalIgnoreCase));
        }

        private async Task<IReadOnlyList<SidhCandidate>> ReadAsync(CancellationToken cancellationToken)
        {
            var timer = Stopwatch.StartNew();
            List<CandidateImport> rows = await _db.CandidateImports.AsNoTracking()
                .OrderBy(r => r.Id)
                .ToListAsync(cancellationToken);
            IReadOnlyDictionary<string, int> stateIds = await _states.GetStateIdMapAsync(cancellationToken);

            var stats = new CandidateImportStats();
            IReadOnlyList<SidhCandidate> candidates = CandidateImportMapper.Map(rows, stateIds, stats);

            _logger.LogInformation(
                "Read {Kept} candidate(s) from dbo.CandidateImport in {Ms} ms: {Rows} row(s), {NoId} without candidate_id, "
                + "{Duplicates} repeated candidate_id (last row used), {BadPhone} with a phone that is not a valid mobile number "
                + "(not sent to), {BadDate} with an unreadable certification date.",
                stats.Kept, timer.ElapsedMilliseconds, stats.Rows, stats.NoCandidateId, stats.Duplicates, stats.BadPhone, stats.BadDate);

            if (stats.UnmatchedStates.Count > 0)
            {
                _logger.LogWarning(
                    "State names in dbo.CandidateImport that match no active state (these candidates have no state language and "
                    + "are left out of campaigns that target states): {States}",
                    string.Join("; ", stats.UnmatchedStates.OrderByDescending(s => s.Value).Take(20).Select(s => $"{s.Key} ({s.Value})")));
            }

            if (stats.UnknownLanguages.Count > 0)
            {
                _logger.LogWarning(
                    "Preferred Language values in dbo.CandidateImport that match no known language (their state's language is "
                    + "used instead): {Languages}",
                    string.Join("; ", stats.UnknownLanguages.OrderByDescending(s => s.Value).Take(20).Select(s => $"{s.Key} ({s.Value})")));
            }

            return candidates;
        }

        private IReadOnlyList<SidhCandidate> Remember(IReadOnlyList<SidhCandidate> value)
        {
            if (_settings.EffectiveCacheSeconds > 0)
            {
                _cache.Set(CacheKey, value, TimeSpan.FromSeconds(_settings.EffectiveCacheSeconds));
            }

            return value;
        }
    }
}
