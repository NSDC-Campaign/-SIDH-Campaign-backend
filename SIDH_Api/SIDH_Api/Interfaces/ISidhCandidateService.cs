using SIDH_Api.Integrations.Sidh;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Reads candidates from the external SIDH directory, or (Sidh:Source = "Database") from dbo.CandidateImport, a
    /// client file loaded into the database. The application never writes candidate names or phone numbers anywhere
    /// else: they stay in memory while in use.
    /// </summary>
    public interface ISidhCandidateService
    {
        Task<IReadOnlyList<SidhCandidate>> GetCandidatesAsync(CancellationToken cancellationToken = default);

        Task<SidhCandidate?> GetCandidateByReferenceIdAsync(string referenceId, CancellationToken cancellationToken = default);

        /// <summary>
        /// How many candidates SIDH holds in these states (empty = all states), without downloading them when SIDH can
        /// report the number itself. Only a count: no candidate details.
        /// </summary>
        Task<int> CountAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default);

        /// <summary>
        /// Candidates in these states (empty = all), read from SIDH with its state filter when the whole list is not
        /// already held, so a campaign reads only its own states. May also return candidates SIDH gives no state ID for;
        /// the caller places them by state name.
        /// </summary>
        Task<IReadOnlyList<SidhCandidate>> GetCandidatesInStatesAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default);

        /// <summary>Reads the whole list again and replaces the held copy, while requests keep using the current one.</summary>
        Task RefreshAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// These candidates from the list held now, by reference ID (those no longer in it are left out). Used by a long
        /// SMS send, which keeps only reference IDs and looks up each batch, so it never keeps an old copy of the list
        /// in memory after a sync. This default looks through the whole list; a source with an index overrides it.
        /// </summary>
        async Task<IReadOnlyDictionary<string, SidhCandidate>> FindAsync(
            IReadOnlyCollection<string> referenceIds, CancellationToken cancellationToken = default)
        {
            var wanted = new HashSet<string>(referenceIds, StringComparer.OrdinalIgnoreCase);
            var found = new Dictionary<string, SidhCandidate>(wanted.Count, StringComparer.OrdinalIgnoreCase);
            foreach (SidhCandidate candidate in await GetCandidatesAsync(cancellationToken))
            {
                if (wanted.Contains(candidate.ReferenceId))
                {
                    found.TryAdd(candidate.ReferenceId, candidate);
                }
            }

            return found;
        }
    }
}
