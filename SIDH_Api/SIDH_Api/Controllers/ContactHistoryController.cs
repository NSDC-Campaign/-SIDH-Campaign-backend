using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.ContactHistory;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// How often one person has been contacted and on which channels. A read of personal data, so it needs the Reporting
    /// policy and every look-up is recorded in the audit trail (who, which reference ID, how many contacts were shown).
    /// </summary>
    [ApiController]
    [Route("api/contact-history")]
    [Authorize]
    public class ContactHistoryController : ControllerBase
    {
        public const string ViewAction = "ViewContactHistory";

        private readonly IContactHistoryService _history;
        private readonly IAuditService _audit;

        public ContactHistoryController(IContactHistoryService history, IAuditService audit)
        {
            _history = history;
            _audit = audit;
        }

        [HttpGet("{referenceId}")]
        public async Task<IActionResult> Get(string referenceId, CancellationToken cancellationToken)
        {
            ServiceResult<ContactHistoryResponse> result = await _history.GetAsync(referenceId, cancellationToken);

            if (result.Success && result.Data is { } data)
            {
                string? value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
                int? userId = int.TryParse(value, out int id) ? id : null;

                // The reference ID is an identifier, not a detail; the count is all that is recorded about what was shown.
                await _audit.LogAsync(userId, ViewAction, "Person", data.ReferenceId, CancellationToken.None,
                    $"{data.TotalAttempts} contact(s) on {data.ChannelsUsed} channel(s) shown");
            }

            return StatusCode(result.StatusCode, new { success = result.Success, message = result.Message, data = result.Data });
        }
    }
}
