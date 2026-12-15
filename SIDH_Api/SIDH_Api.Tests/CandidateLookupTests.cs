using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Looking up a batch of candidates by reference ID in the list held now (used by long SMS sends).</summary>
    public class CandidateLookupTests
    {
        private sealed class ListSource : ISidhCandidateService
        {
            private readonly List<SidhCandidate> _all;
            public ListSource(params string[] ids) => _all = ids.Select(id => new SidhCandidate { ReferenceId = id }).ToList();
            public Task<IReadOnlyList<SidhCandidate>> GetCandidatesAsync(CancellationToken cancellationToken = default) =>
                Task.FromResult<IReadOnlyList<SidhCandidate>>(_all);
            public Task<SidhCandidate?> GetCandidateByReferenceIdAsync(string referenceId, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task<int> CountAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task<IReadOnlyList<SidhCandidate>> GetCandidatesInStatesAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default) =>
                throw new NotSupportedException();
            public Task RefreshAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        }

        [Fact]
        public async Task A_batch_is_found_by_reference_id_and_those_no_longer_listed_are_left_out()
        {
            ISidhCandidateService source = new ListSource("A1", "A2", "A3");

            IReadOnlyDictionary<string, SidhCandidate> found = await source.FindAsync(new[] { "a1", "A3", "GONE" });

            Assert.Equal(2, found.Count);
            Assert.Equal("A1", found["a1"].ReferenceId);
            Assert.Equal("A3", found["A3"].ReferenceId);
            Assert.False(found.ContainsKey("GONE"));
        }

        [Fact]
        public void The_still_loading_message_says_to_try_again()
        {
            Assert.Contains("still loading", new CandidatesLoadingException().Message);
            Assert.Contains("could not be read", new CandidatesLoadingException(readFailed: true).Message);
        }
    }
}
