using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Consent;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Records, shows and (only for retention and erasure) removes consent evidence. Consent is recorded as events
    /// that are never edited; see <see cref="Helpers.ConsentChain"/> and Scripts/2026-10-21_ConsentRecords.sql.
    /// </summary>
    public interface IConsentService
    {
        /// <summary>Records that the person agreed (or, with <see cref="Helpers.ConsentChain.Withdrawn"/>, withdrew).</summary>
        Task RecordAsync(ConsentEntry entry, CancellationToken cancellationToken = default);

        /// <summary>One person's consent history with the result of re-checking its chain.</summary>
        Task<ServiceResult<ConsentHistory>> GetHistoryAsync(string referenceId, CancellationToken cancellationToken = default);

        /// <summary>Whether consent is currently in force for the person (the latest event for the campaign is "Given").</summary>
        Task<bool> HasConsentAsync(string referenceId, int campaignId, CancellationToken cancellationToken = default);

        /// <summary>Retention/erasure only: deletes a person's consent records, except those in campaigns under legal hold.</summary>
        Task<int> EraseForPersonAsync(string referenceId, IReadOnlyCollection<int> heldCampaigns, bool apply, CancellationToken cancellationToken = default);

        /// <summary>Retention only: counts or deletes events recorded before <paramref name="cutoff"/> that no hold covers.</summary>
        Task<(int Eligible, int Held, DateTime? Oldest, int Deleted)> PurgeBeforeAsync(
            DateTime cutoff, IReadOnlyCollection<int> heldCampaigns, IReadOnlyCollection<string> heldReferences, int max, bool apply,
            CancellationToken cancellationToken = default);
    }
}
