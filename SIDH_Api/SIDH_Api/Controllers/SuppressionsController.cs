using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Suppressions;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// The do-not-contact list, for staff. A person on it for a channel is skipped by every campaign, send,
    /// retry and push on that channel. People can also add themselves from their form link
    /// (<c>POST api/forms/token/{token}/opt-out</c>).
    /// </summary>
    [ApiController]
    [Route("api/suppressions")]
    [Authorize]
    public class SuppressionsController : ControllerBase
    {
        private readonly ISuppressionService _suppressions;

        public SuppressionsController(ISuppressionService suppressions)
        {
            _suppressions = suppressions;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] SuppressionQueryParameters query, CancellationToken cancellationToken) =>
            ToActionResult(await _suppressions.ListAsync(query, cancellationToken));

        [HttpPost]
        public async Task<IActionResult> Add([FromBody] AddSuppressionRequest request, CancellationToken cancellationToken) =>
            ToActionResult(await _suppressions.AddAsync(request, GetUserId(), cancellationToken));

        [HttpDelete("{id:long}")]
        public async Task<IActionResult> Remove(long id, [FromBody] RemoveSuppressionRequest? request, CancellationToken cancellationToken) =>
            ToActionResult(await _suppressions.RemoveAsync(id, request ?? new RemoveSuppressionRequest(), GetUserId(), cancellationToken));

        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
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
