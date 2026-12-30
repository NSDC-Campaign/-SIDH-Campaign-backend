using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Candidates;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// The Candidates page: people by what happened to them. View only; reference IDs and states, never names, numbers
    /// or e-mail addresses. Looking at the list and downloading it are audited, with counts and never with filter values.
    /// </summary>
    [ApiController]
    [Route("api/candidates")]
    [Authorize]
    public class CandidatesController : ControllerBase
    {
        private readonly ICandidateSearchService _candidates;
        private readonly IAuditService _audit;

        public CandidatesController(ICandidateSearchService candidates, IAuditService audit)
        {
            _candidates = candidates;
            _audit = audit;
        }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] CandidateSearchPageQuery query, CancellationToken cancellationToken)
        {
            ServiceResult<CandidatePage> result = await _candidates.GetPageAsync(query, cancellationToken);
            if (result.Success && result.Data is { } page)
            {
                await AuditAsync(ReadAudit.ViewCandidates, query, $"page {page.Page}; {page.Items.Count} people");
            }

            return ToActionResult(result);
        }

        [HttpGet("count")]
        public async Task<IActionResult> Count([FromQuery] CandidateSearchQuery query, CancellationToken cancellationToken) =>
            ToActionResult(await _candidates.CountAsync(query, cancellationToken));

        /// <summary>The campaigns for the filter: id, name and channel.</summary>
        [HttpGet("campaigns")]
        public async Task<IActionResult> Campaigns(CancellationToken cancellationToken) =>
            ToActionResult(ServiceResult<List<CandidateCampaignOption>>.Ok(await _candidates.GetCampaignsAsync(cancellationToken)));

        /// <summary>The filtered list as a CSV file that opens in Excel, sent while it is being read.</summary>
        [HttpGet("export")]
        [Authorize(Policy = AccessPolicies.DataExport)]
        public async Task<IActionResult> Export([FromQuery] CandidateSearchQuery query, CancellationToken cancellationToken)
        {
            ServiceResult<bool> check = await _candidates.CheckExportAsync(query, cancellationToken);
            if (!check.Success)
            {
                return ToActionResult(check);
            }

            // Recorded before the first row leaves, so a download cut short is on record too.
            await AuditAsync(ReadAudit.ExportCandidates, query, "started");

            Response.ContentType = "text/csv; charset=utf-8";
            Response.Headers.ContentDisposition = $"attachment; filename=\"candidates-{DateTime.UtcNow.AddMinutes(330):yyyyMMdd-HHmm}.csv\"";

            // With a byte order mark, so spreadsheet programs read the file as UTF-8.
            await using (var writer = new StreamWriter(Response.Body, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), 32 * 1024, leaveOpen: true))
            {
                int rows = await _candidates.WriteCsvAsync(query, writer, cancellationToken);
                await AuditAsync(ReadAudit.ExportCandidates, query, $"{rows} row(s)");
            }

            return new EmptyResult();
        }

        private Task AuditAsync(string action, CandidateSearchQuery query, string what)
        {
            int filters = CandidateStatus.FilterCount(query);
            string detail = what + (filters > 0 ? $"; {filters} filter(s)" : string.Empty) + (query.Search is not null ? "; text search" : string.Empty);
            return _audit.LogAsync(ReadAudit.UserIdOf(User), action, "Candidate", "list", CancellationToken.None, detail);
        }

        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new { success = result.Success, message = result.Message, data = result.Data });
    }
}
