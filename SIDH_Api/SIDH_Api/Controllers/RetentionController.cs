using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Retention;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Privacy administration: the retention purge, erasure of one person's records, legal holds and the deletion log.
    /// Every endpoint needs the DataProtection policy, which is closed to everyone but the super-admin until a role
    /// list is configured. Anything that deletes counts first (dry run by default) and needs an explicit confirmation.
    /// </summary>
    [ApiController]
    [Route("api/retention")]
    [Authorize]
    public class RetentionController : ControllerBase
    {
        private readonly IDataRetentionService _retention;
        private readonly RetentionSettings _settings;

        public RetentionController(IDataRetentionService retention, IOptions<RetentionSettings> settings)
        {
            _retention = retention;
            _settings = settings.Value;
        }

        /// <summary>What a purge would delete right now. Changes nothing.</summary>
        [HttpGet("preview")]
        public async Task<IActionResult> Preview(CancellationToken cancellationToken) =>
            Ok(new { success = true, message = "Success", data = await _retention.PreviewAsync(cancellationToken) });

        /// <summary>Runs the purge. Without Apply it only counts. With Apply it deletes and needs Confirm = "DELETE".</summary>
        [HttpPost("run")]
        public async Task<IActionResult> Run([FromBody] RunPurgeRequest? request, CancellationToken cancellationToken)
        {
            request ??= new RunPurgeRequest();

            if (request.Apply)
            {
                if (!_settings.Enabled)
                {
                    return StatusCode(StatusCodes.Status409Conflict, new
                    {
                        success = false,
                        message = "Retention is not enabled (Retention__Enabled), so nothing can be deleted. A dry run (apply = false) still works.",
                        data = (object?)null,
                    });
                }

                if (!string.Equals(request.Confirm, "DELETE", StringComparison.Ordinal))
                {
                    return BadRequest(new { success = false, message = "To delete, send confirm = \"DELETE\". Nothing was deleted.", data = (object?)null });
                }
            }

            PurgeReport report = await _retention.RunPurgeAsync(request.Apply, GetUserId(), cancellationToken);
            return Ok(new { success = true, message = report.Applied ? "Purge completed." : "Dry run: nothing was deleted.", data = report });
        }

        /// <summary>What becomes due in the next N days, so the Client can warn people first (default 7).</summary>
        [HttpGet("upcoming")]
        public async Task<IActionResult> Upcoming([FromQuery] int days = 7, CancellationToken cancellationToken = default) =>
            Ok(new { success = true, message = "Success", data = await _retention.GetUpcomingAsync(days, cancellationToken) });

        /// <summary>Counts (default) or erases one person's records. Refuses if a legal hold applies.</summary>
        [HttpPost("erase")]
        public async Task<IActionResult> Erase([FromBody] ErasePersonRequest request, CancellationToken cancellationToken) =>
            ToActionResult(await _retention.ErasePersonAsync(request, GetUserId(), cancellationToken));

        [HttpGet("holds")]
        public async Task<IActionResult> Holds([FromQuery] bool includeLifted = false, CancellationToken cancellationToken = default) =>
            ToActionResult(await _retention.ListHoldsAsync(includeLifted, cancellationToken));

        [HttpPost("holds")]
        public async Task<IActionResult> AddHold([FromBody] AddLegalHoldRequest request, CancellationToken cancellationToken) =>
            ToActionResult(await _retention.AddHoldAsync(request, GetUserId(), cancellationToken));

        [HttpDelete("holds/{id:long}")]
        public async Task<IActionResult> LiftHold(long id, CancellationToken cancellationToken) =>
            ToActionResult(await _retention.LiftHoldAsync(id, GetUserId(), cancellationToken));

        [HttpGet("deletion-log")]
        public async Task<IActionResult> DeletionLog([FromQuery] int take = 100, CancellationToken cancellationToken = default) =>
            ToActionResult(await _retention.GetDeletionLogAsync(take, cancellationToken));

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
