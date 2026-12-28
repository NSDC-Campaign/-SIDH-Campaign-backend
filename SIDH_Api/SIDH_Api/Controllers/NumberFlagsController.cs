using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// "Numbers to fix": candidates whose number an agent found to be wrong. While flagged they are left out of every
    /// campaign. Staff list them by state, export them for SIDH to correct, and clear a flag (with a note) once the
    /// number is fixed. Seeing the list needs reporting access; clearing needs campaign access (see the role table).
    /// </summary>
    [ApiController]
    [Route("api/number-flags")]
    [Authorize]
    public class NumberFlagsController : ControllerBase
    {
        private readonly INumberFlagService _flags;

        public NumberFlagsController(INumberFlagService flags)
        {
            _flags = flags;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] NumberFlagQueryParameters query, CancellationToken cancellationToken) =>
            ToActionResult(await _flags.ListAsync(query, cancellationToken));

        [HttpGet("export")]
        [Authorize(Policy = AccessPolicies.DataExport)]
        public async Task<IActionResult> Export([FromQuery] NumberFlagQueryParameters query, CancellationToken cancellationToken)
        {
            ServiceResult<string> result = await _flags.ExportCsvAsync(query, GetUserId(), cancellationToken);
            if (!result.Success || result.Data is null)
            {
                return ToActionResult(result);
            }

            // A BOM so spreadsheet programs read the file as UTF-8.
            byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(result.Data)).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"numbers-to-fix-{DateTime.UtcNow:yyyyMMdd}.csv");
        }

        [HttpPost("{id:long}/clear")]
        public async Task<IActionResult> Clear(long id, [FromBody] ClearNumberFlagRequest request, CancellationToken cancellationToken) =>
            ToActionResult(await _flags.ClearAsync(id, request, GetUserId(), cancellationToken));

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
