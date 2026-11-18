using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Ivrs;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/ivrs")]
    [Authorize]
    public class IvrsController : ControllerBase
    {
        private readonly IIvrsService _ivrsService;

        public IvrsController(IIvrsService ivrsService)
        {
            _ivrsService = ivrsService;
        }

        [HttpPost("call-campaign")]
        public async Task<IActionResult> CreateCallCampaign([FromBody] CreateCallCampaignRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.CreateCallCampaignAsync(request, GetUserId(), cancellationToken));
        }

        [HttpPost("retry/{id:long}")]
        public async Task<IActionResult> RetryCall(long id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.RetryCallAsync(id, GetUserId(), cancellationToken));
        }

        [HttpPost("retry")]
        public async Task<IActionResult> RetryCalls([FromBody] RetryCallsRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.RetryCallsAsync(request ?? new RetryCallsRequest(), GetUserId(), cancellationToken));
        }

        [HttpGet("status/{id:long}")]
        public async Task<IActionResult> GetCallStatus(long id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.GetCallStatusAsync(id, cancellationToken));
        }

        [HttpGet("reports")]
        public async Task<IActionResult> GetReports([FromQuery] IvrsReportQueryParameters parameters, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.GetReportsAsync(parameters, cancellationToken));
        }

        [HttpGet("analytics")]
        public async Task<IActionResult> GetAnalytics(
            [FromQuery] int? campaignId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.GetAnalyticsAsync(campaignId, fromDate, toDate, cancellationToken));
        }

        [HttpPost("callback-requests")]
        public async Task<IActionResult> CreateCallbackRequest([FromBody] CallbackRequestInput request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.CreateCallbackRequestAsync(request, GetUserId(), cancellationToken));
        }

        [HttpGet("callback-requests")]
        public async Task<IActionResult> GetCallbackRequests([FromQuery] int? campaignId, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ivrsService.GetCallbackRequestsAsync(campaignId, cancellationToken));
        }

        // ------------------------------------------------------------- Helpers
        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier)
                             ?? User.FindFirstValue("sub");
            return int.TryParse(value, out int userId) ? userId : 0;
        }

        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new
            {
                success = result.Success,
                message = result.Message,
                data = result.Data
            });
    }
}
