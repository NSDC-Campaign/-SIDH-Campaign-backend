using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.WhatsApp;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/whatsapp")]
    [Authorize]
    public class WhatsAppController : ControllerBase
    {
        private readonly IWhatsAppService _whatsAppService;

        public WhatsAppController(IWhatsAppService whatsAppService)
        {
            _whatsAppService = whatsAppService;
        }

        [HttpPost("send")]
        public async Task<IActionResult> Send([FromBody] SendWhatsAppMessageRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.SendAsync(request, GetUserId(), cancellationToken));
        }

        [HttpGet("logs")]
        public async Task<IActionResult> GetLogs([FromQuery] WhatsAppLogQueryParameters parameters, CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.GetLogsAsync(parameters, cancellationToken));
        }

        [HttpGet("status/{id:long}")]
        public async Task<IActionResult> GetStatus(long id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.GetStatusAsync(id, cancellationToken));
        }

        [HttpGet("delivery-report")]
        public async Task<IActionResult> GetDeliveryReport(
            [FromQuery] int? campaignId,
            [FromQuery] DateTime? fromDate,
            [FromQuery] DateTime? toDate,
            CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.GetDeliveryReportAsync(campaignId, fromDate, toDate, cancellationToken));
        }

        [HttpPost("retry/{id:long}")]
        public async Task<IActionResult> Retry(long id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.RetryAsync(id, GetUserId(), cancellationToken));
        }

        [HttpPost("retry-failed")]
        public async Task<IActionResult> RetryFailed([FromBody] RetryFailedWhatsAppRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.RetryFailedAsync(request ?? new RetryFailedWhatsAppRequest(), GetUserId(), cancellationToken));
        }

        [HttpGet("templates")]
        public async Task<IActionResult> GetTemplates([FromQuery] int? providerId, CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.GetTemplatesAsync(providerId, cancellationToken));
        }

        [HttpPost("templates")]
        public async Task<IActionResult> CreateTemplate([FromBody] CreateWhatsAppTemplateRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _whatsAppService.CreateTemplateAsync(request, GetUserId(), cancellationToken));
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
