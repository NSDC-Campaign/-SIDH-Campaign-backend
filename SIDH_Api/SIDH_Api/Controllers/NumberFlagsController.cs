using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Exports;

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
        private readonly IAuditService _audit;
        private readonly IListExporter _exporter;

        public NumberFlagsController(INumberFlagService flags, IAuditService audit, IListExporter exporter)
        {
            _flags = flags;
            _audit = audit;
            _exporter = exporter;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] NumberFlagQueryParameters query, CancellationToken cancellationToken) =>
            ToActionResult(await _flags.ListAsync(query, cancellationToken));

        /// <summary>The list, with the same filters, as an Excel file.</summary>
        [HttpGet("export")]
        [Authorize(Policy = AccessPolicies.DataExport)]
        public async Task<IActionResult> Export([FromQuery] NumberFlagQueryParameters query, CancellationToken cancellationToken)
        {
            ServiceResult<ExportPlan> plan = await _flags.PlanExportAsync(query, cancellationToken);
            if (!plan.Success || plan.Data is null)
            {
                return ToActionResult(plan);
            }

            ServiceResult<int> sent = await _exporter.SendAsync(plan.Data, Response,
                what => _audit.LogAsync(ReadAudit.UserIdOf(User), ReadAudit.ExportNumberFlags, "NumberFlag", null, CancellationToken.None, what),
                cancellationToken);
            return sent.Success ? new EmptyResult() : ToActionResult(sent);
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
