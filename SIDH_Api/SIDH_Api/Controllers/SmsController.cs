using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Sms;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/sms")]
    [Authorize]
    public class SmsController : ControllerBase
    {
        private readonly ISmsService _smsService;

        public SmsController(ISmsService smsService)
        {
            _smsService = smsService;
        }

        [HttpPost("send")]
        public async Task<IActionResult> Send([FromBody] SendSmsRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _smsService.SendAsync(request, GetUserId(), cancellationToken));
        }

        /// <summary>Sends one message to all (or the selected) SIDH candidates for a campaign.</summary>
        [HttpPost("send-bulk")]
        public async Task<IActionResult> SendBulk([FromBody] SendBulkSmsRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _smsService.SendBulkAsync(request, GetUserId(), cancellationToken));
        }

        [HttpGet("logs")]
        public async Task<IActionResult> GetLogs([FromQuery] SmsLogQueryParameters parameters, CancellationToken cancellationToken)
        {
            return ToActionResult(await _smsService.GetLogsAsync(parameters, cancellationToken));
        }

        [HttpGet("status/{id:long}")]
        public async Task<IActionResult> GetStatus(long id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _smsService.GetStatusAsync(id, cancellationToken));
        }

        [HttpPost("retry/{id:long}")]
        public async Task<IActionResult> Retry(long id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _smsService.RetryAsync(id, GetUserId(), cancellationToken));
        }

        [HttpGet("delivery-report")]
        public async Task<IActionResult> GetDeliveryReport(
            [FromQuery] int? campaignId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            CancellationToken cancellationToken)
        {
            return ToActionResult(await _smsService.GetDeliveryReportAsync(campaignId, fromDate, toDate, cancellationToken));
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
