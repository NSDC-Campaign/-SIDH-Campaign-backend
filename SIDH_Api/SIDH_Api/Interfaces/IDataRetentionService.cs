using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Retention;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Retention purge, erasure by reference ID and legal holds. Deletion is deliberate: a purge counts first and
    /// deletes only when asked to and confirmed, erasure refuses anything under a hold, and every step is logged.
    /// </summary>
    public interface IDataRetentionService
    {
        /// <summary>Counts what a purge would delete under the current settings and holds. Changes nothing.</summary>
        Task<PurgeReport> PreviewAsync(CancellationToken cancellationToken = default);

        /// <summary>The purge. <paramref name="apply"/> false only counts; true deletes (oldest first, at most MaxRowsPerRun per data set).</summary>
        Task<PurgeReport> RunPurgeAsync(bool apply, int? userId, CancellationToken cancellationToken = default);

        /// <summary>What becomes due in the next <paramref name="days"/> days.</summary>
        Task<UpcomingDeletions> GetUpcomingAsync(int days, CancellationToken cancellationToken = default);

        /// <summary>Counts, or removes, one person's records from every personal-data table. Refuses if a legal hold applies.</summary>
        Task<ServiceResult<ErasePersonResult>> ErasePersonAsync(ErasePersonRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<LegalHoldResponse>> AddHoldAsync(AddLegalHoldRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> LiftHoldAsync(long holdId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<IReadOnlyList<LegalHoldResponse>>> ListHoldsAsync(bool includeLifted, CancellationToken cancellationToken = default);

        Task<ServiceResult<IReadOnlyList<DeletionLogResponse>>> GetDeletionLogAsync(int take, CancellationToken cancellationToken = default);
    }
}
