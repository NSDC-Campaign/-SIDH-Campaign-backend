using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Analytics;
using SIDH_Api.Helpers;

namespace SIDH_Api.Interfaces
{
    /// <summary>The analytics dashboard: every chart's figures for one set of filters, in one response.</summary>
    public interface IAnalyticsService
    {
        Task<ServiceResult<AnalyticsDashboardResponse>> GetDashboardAsync(AnalyticsRules.Filter filter, CancellationToken cancellationToken = default);
    }
}
