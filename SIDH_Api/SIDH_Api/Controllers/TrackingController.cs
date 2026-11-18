using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Candidate-facing tracking. Authenticated only by the recipient's secure
    /// token (no login), so the endpoint is anonymous.
    /// </summary>
    [ApiController]
    [Route("api/track")]
    public class TrackingController : ControllerBase
    {
        private readonly ICampaignRecipientService _recipients;

        public TrackingController(ICampaignRecipientService recipients)
        {
            _recipients = recipients;
        }

        /// <summary>Candidate opened/submitted the form — marks the recipient as submitted.</summary>
        [HttpPost("form-submitted/{token}")]
        [AllowAnonymous]
        public async Task<IActionResult> MarkFormSubmitted(string token, CancellationToken cancellationToken)
        {
            ServiceResult<CampaignRecipientResponse> result =
                await _recipients.MarkFormSubmittedAsync(token, cancellationToken);

            // Anonymous caller: confirm the outcome and nothing else. The full recipient record
            // (campaign id, the candidate's reference id in the client's system, delivery
            // timeline) is for the signed-in campaign screens, not for whoever holds a link.
            return StatusCode(result.StatusCode, new
            {
                success = result.Success,
                message = result.Message,
                data = result.Success ? new { formSubmitted = result.Data?.FormSubmitted ?? false } : null,
            });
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
