using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Candidates;
using SIDH_Api.Services.Exports;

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

        /// <summary>The matching rows with the same filters, ready to be written as an Excel file, read a slice at a time.</summary>
        Task<ServiceResult<ExportPlan>> PlanExportAsync(CandidateSearchQuery query, CancellationToken cancellationToken = default);
    }
}
