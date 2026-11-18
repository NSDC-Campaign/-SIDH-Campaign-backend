using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// One person's consent history, for answering a rights request (SIDH-PRIV-03): when they agreed or withdrew, for what,
    /// under which version of the privacy notice, and whether the record still verifies. Read-only; consent is only ever
    /// added to by the form and the do-not-contact list. Privacy-administration policy (super-admin only by default).
    /// </summary>
    [ApiController]
    [Route("api/consent")]
    [Authorize]
    public class ConsentController : ControllerBase
    {
        private readonly IConsentService _consent;

        public ConsentController(IConsentService consent)
        {
            _consent = consent;
        }

        [HttpGet("{referenceId}")]
        public async Task<IActionResult> History(string referenceId, CancellationToken cancellationToken)
        {
            var result = await _consent.GetHistoryAsync(referenceId, cancellationToken);
            return StatusCode(result.StatusCode, new { success = result.Success, message = result.Message, data = result.Data });
        }
    }
}
