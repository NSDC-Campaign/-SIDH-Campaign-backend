using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/dashboard")]
    [Authorize]
    public class DashboardController : ControllerBase
    {
        private readonly IDashboardService _dashboardService;

        public DashboardController(IDashboardService dashboardService)
        {
            _dashboardService = dashboardService;
        }

        [HttpGet("summary")]
        public async Task<IActionResult> GetSummary()
        {
            return ToActionResult(await _dashboardService.GetSummaryAsync());
        }

        [HttpGet("campaign-statistics")]
        public async Task<IActionResult> GetCampaignStatistics()
        {
            return ToActionResult(await _dashboardService.GetCampaignStatisticsAsync());
        }

        [HttpGet("sms-statistics")]
        public async Task<IActionResult> GetSmsStatistics()
        {
            return ToActionResult(await _dashboardService.GetSmsStatisticsAsync());
        }

        [HttpGet("whatsapp-statistics")]
        public async Task<IActionResult> GetWhatsAppStatistics()
        {
            return ToActionResult(await _dashboardService.GetWhatsAppStatisticsAsync());
        }

        [HttpGet("ivrs-statistics")]
        public async Task<IActionResult> GetIvrsStatistics()
        {
            return ToActionResult(await _dashboardService.GetIvrsStatisticsAsync());
        }

        [HttpGet("form-statistics")]
        public async Task<IActionResult> GetFormStatistics()
        {
            return ToActionResult(await _dashboardService.GetFormStatisticsAsync());
        }

        /// <summary>Chart-ready Forms-era insights, optionally scoped to one state and/or campaign.</summary>
        [HttpGet("form-insights")]
        public async Task<IActionResult> GetFormInsights(
            [FromQuery] int? stateId, [FromQuery] int? campaignId, CancellationToken cancellationToken)
        {
            return ToActionResult(await _dashboardService.GetFormInsightsAsync(stateId, campaignId, cancellationToken));
        }

        [HttpGet("recent-activities")]
        public async Task<IActionResult> GetRecentActivities([FromQuery] int count = 20)
        {
            return ToActionResult(await _dashboardService.GetRecentActivitiesAsync(count));
        }

        [HttpGet("top-campaigns")]
        public async Task<IActionResult> GetTopCampaigns([FromQuery] int count = 5)
        {
            return ToActionResult(await _dashboardService.GetTopCampaignsAsync(count));
        }

        // ------------------------------------------------------------- Helpers
        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new
            {
                success = result.Success,
                message = result.Message,
                data = result.Data
            });
    }
}
