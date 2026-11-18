using SIDH_Api.Integrations.Sidh;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Reads candidates from the external SIDH directory. Results are transient and
    /// must never be persisted (name / phone stay in memory only).
    /// </summary>
    public interface ISidhCandidateService
    {
        Task<IReadOnlyList<SidhCandidate>> GetCandidatesAsync(CancellationToken cancellationToken = default);

        Task<SidhCandidate?> GetCandidateByReferenceIdAsync(string referenceId, CancellationToken cancellationToken = default);
    }
}
