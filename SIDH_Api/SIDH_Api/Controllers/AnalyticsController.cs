using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Analytics;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// The analytics dashboard. One aggregated read per filter change, so the page never asks once per chart. Counts
    /// only (no names, numbers or reference IDs), so it needs the Reporting policy like the existing dashboard.
    /// </summary>
    [ApiController]
    [Route("api/analytics")]
    [Authorize]
    public class AnalyticsController : ControllerBase
    {
        private readonly IAnalyticsService _analytics;

        public AnalyticsController(IAnalyticsService analytics)
        {
            _analytics = analytics;
        }

        /// <param name="from">First day (Indian date, yyyy-MM-dd) a campaign may have been created; empty for all time.</param>
        /// <param name="to">Last day, inclusive.</param>
        /// <param name="stateIds">Comma-separated state ids; empty for all states.</param>
        /// <param name="channels">Comma-separated: WhatsApp, SMS, IVR, AgentCalling; empty for all channels.</param>
        /// <param name="campaignId">One campaign, optional.</param>
        [HttpGet("dashboard")]
        public async Task<IActionResult> Dashboard(
            [FromQuery] DateOnly? from, [FromQuery] DateOnly? to, [FromQuery] string? stateIds, [FromQuery] string? channels,
            [FromQuery] int? campaignId, CancellationToken cancellationToken)
        {
            (AnalyticsRules.Filter? filter, string? error) = AnalyticsRules.ParseFilter(from, to, stateIds, channels, campaignId);
            if (filter is null)
            {
                return BadRequest(new { success = false, message = error, data = (object?)null });
            }

            ServiceResult<AnalyticsDashboardResponse> result = await _analytics.GetDashboardAsync(filter, cancellationToken);
            return StatusCode(result.StatusCode, new { success = result.Success, message = result.Message, data = result.Data });
        }
    }
}
