using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Common;

namespace SIDH_Api.Interfaces
{
    public interface ICampaignService
    {
        Task<ServiceResult<PagedResult<CampaignSummaryResponse>>> GetCampaignsAsync(
            CampaignQueryParameters parameters, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDetailResponse>> GetCampaignAsync(
            int campaignId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDetailResponse>> CreateCampaignAsync(
            CreateCampaignRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDetailResponse>> UpdateCampaignAsync(
            int campaignId, UpdateCampaignRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> DeleteCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDetailResponse>> StartCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDetailResponse>> StopCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDetailResponse>> ScheduleCampaignAsync(
            int campaignId, ScheduleCampaignRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDetailResponse>> RetryCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignDashboardResponse>> GetDashboardAsync(
            int campaignId, CancellationToken cancellationToken = default);

        Task<ServiceResult<PagedResult<CampaignRecipientResponse>>> GetRecipientsAsync(
            int campaignId, CampaignRecipientQueryParameters parameters, CancellationToken cancellationToken = default);

        Task<ServiceResult<IReadOnlyList<CampaignHistoryEntry>>> GetHistoryAsync(
            int campaignId, CancellationToken cancellationToken = default);
    }
}
