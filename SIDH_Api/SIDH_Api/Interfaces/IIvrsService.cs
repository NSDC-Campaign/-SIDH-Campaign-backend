using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.Ivrs;

namespace SIDH_Api.Interfaces
{
    public interface IIvrsService
    {
        Task<ServiceResult<CreateCallCampaignResponse>> CreateCallCampaignAsync(
            CreateCallCampaignRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<IvrsCallResponse>> RetryCallAsync(
            long ivrsLogId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<RetryCallsResponse>> RetryCallsAsync(
            RetryCallsRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<IvrsCallStatusResponse>> GetCallStatusAsync(
            long ivrsLogId, CancellationToken cancellationToken = default);

        Task<ServiceResult<PagedResult<IvrsCallResponse>>> GetReportsAsync(
            IvrsReportQueryParameters parameters, CancellationToken cancellationToken = default);

        Task<ServiceResult<IvrsAnalyticsResponse>> GetAnalyticsAsync(
            int? campaignId, DateTime? fromDate, DateTime? toDate, CancellationToken cancellationToken = default);

        Task<ServiceResult<IvrsCallResponse>> CreateCallbackRequestAsync(
            CallbackRequestInput request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<IReadOnlyList<IvrsCallResponse>>> GetCallbackRequestsAsync(
            int? campaignId, CancellationToken cancellationToken = default);
    }
}
