using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Dashboard;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Read-only analytics aggregations that back the dashboard UI. Every method
    /// runs asynchronous, projection-only EF Core queries (no entity tracking) and
    /// returns chart-ready payloads.
    /// </summary>
    public interface IDashboardService
    {
        Task<ServiceResult<DashboardSummaryResponse>> GetSummaryAsync();

        Task<ServiceResult<CampaignStatisticsResponse>> GetCampaignStatisticsAsync();

        Task<ServiceResult<SmsStatisticsResponse>> GetSmsStatisticsAsync();

        Task<ServiceResult<WhatsAppStatisticsResponse>> GetWhatsAppStatisticsAsync();

        Task<ServiceResult<IvrsStatisticsResponse>> GetIvrsStatisticsAsync();

        Task<ServiceResult<FormStatisticsResponse>> GetFormStatisticsAsync();

        /// <summary>
        /// Chart-ready Forms-era insights, optionally scoped to one state by its
        /// StateId (the unique state key). Null = all states.
        /// </summary>
        Task<ServiceResult<FormInsightsResponse>> GetFormInsightsAsync(
            int? stateId, int? campaignId = null, CancellationToken cancellationToken = default);

        Task<ServiceResult<IReadOnlyList<RecentActivityItem>>> GetRecentActivitiesAsync(int count);

        Task<ServiceResult<IReadOnlyList<TopCampaignItem>>> GetTopCampaignsAsync(int count);
    }
}
