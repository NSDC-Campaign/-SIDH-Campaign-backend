using SIDH_Api.Interfaces;

namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// Development fallback used when no SIDH BaseUrl is configured. Returns a
    /// deterministic placeholder so the send pipeline is exercisable without a live
    /// SIDH environment. Not for production use — configure Sidh:BaseUrl to enable
    /// the real service.
    /// </summary>
    public class StubSidhCandidateService : ISidhCandidateService
    {
        private static readonly IReadOnlyList<SidhCandidate> Candidates = new List<SidhCandidate>
        {
            new() { ReferenceId = "SIDH001", FullName = "SIDH Candidate", MobileNumber = "+10000000000", Gender = "Male" },
        };

        private readonly ILogger<StubSidhCandidateService> _logger;

        public StubSidhCandidateService(ILogger<StubSidhCandidateService> logger)
        {
            _logger = logger;
        }

        public Task<IReadOnlyList<SidhCandidate>> GetCandidatesAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(Candidates);
        }

        public Task<IReadOnlyList<SidhCandidate>> GetCandidatesInStatesAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(Candidates);

        public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<int> CountAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default) =>
            Task.FromResult(stateIds is { Count: > 0 }
                ? Candidates.Count(c => c.StateId is int s && stateIds.Contains(s))
                : Candidates.Count);

        public Task<SidhCandidate?> GetCandidateByReferenceIdAsync(string referenceId, CancellationToken cancellationToken = default)
        {
            _logger.LogWarning(
                "Using the STUB SIDH service for {ReferenceId}. Configure Sidh:BaseUrl for real candidate resolution.",
                referenceId);

            return Task.FromResult<SidhCandidate?>(new SidhCandidate
            {
                ReferenceId = referenceId,
                FullName = "SIDH Candidate",
                MobileNumber = "+10000000000",
                Gender = "Male",
            });
        }
    }
}
