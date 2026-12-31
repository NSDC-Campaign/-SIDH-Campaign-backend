using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Candidates;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Exports;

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
        private readonly IListExporter _exporter;

        public CandidatesController(ICandidateSearchService candidates, IAuditService audit, IListExporter exporter)
        {
            _candidates = candidates;
            _audit = audit;
            _exporter = exporter;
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

        /// <summary>The filtered list as an Excel file, sent while it is being read.</summary>
        [HttpGet("export")]
        [Authorize(Policy = AccessPolicies.DataExport)]
        public async Task<IActionResult> Export([FromQuery] CandidateSearchQuery query, CancellationToken cancellationToken)
        {
            ServiceResult<ExportPlan> plan = await _candidates.PlanExportAsync(query, cancellationToken);
            if (!plan.Success || plan.Data is null)
            {
                return ToActionResult(plan);
            }

            ServiceResult<int> sent = await _exporter.SendAsync(plan.Data, Response,
                what => AuditAsync(ReadAudit.ExportCandidates, query, what), cancellationToken);
            return sent.Success ? new EmptyResult() : ToActionResult(sent);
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
