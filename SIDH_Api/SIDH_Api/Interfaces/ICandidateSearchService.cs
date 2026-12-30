using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Candidates;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// The Candidates page: people by what happened to them (skipped, sent to, answered ...). Reference IDs and states
    /// only; the names and numbers in the NSDC table are never read here.
    /// </summary>
    public interface ICandidateSearchService
    {
        /// <summary>One page of people, in reference ID order.</summary>
        Task<ServiceResult<CandidatePage>> GetPageAsync(CandidateSearchPageQuery query, CancellationToken cancellationToken = default);

        /// <summary>How many people and rows match.</summary>
        Task<ServiceResult<CandidateCount>> CountAsync(CandidateSearchQuery query, CancellationToken cancellationToken = default);

        /// <summary>The campaigns to choose from, newest first.</summary>
        Task<List<CandidateCampaignOption>> GetCampaignsAsync(CancellationToken cancellationToken = default);

        /// <summary>Checks a download before anything is written: the filters, and that it is not too long.</summary>
        Task<ServiceResult<bool>> CheckExportAsync(CandidateSearchQuery query, CancellationToken cancellationToken = default);

        /// <summary>Writes the matching rows as CSV, a slice at a time, so a long list never sits in memory. Returns the row count.</summary>
        Task<int> WriteCsvAsync(CandidateSearchQuery query, TextWriter writer, CancellationToken cancellationToken = default);
    }
}
