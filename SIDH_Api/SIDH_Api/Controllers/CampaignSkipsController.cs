using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// The candidates a campaign meant to contact but did not (SMS and the dialer), and why: the chart counts and the
    /// list. Reference IDs and states only. Reading the list is audited like the recipient list.
    /// </summary>
    [ApiController]
    [Route("api/campaigns/{campaignId:int}/skipped")]
    [Authorize]
    public class CampaignSkipsController : ControllerBase
    {
        private readonly ICampaignSkipService _skips;
        private readonly IAuditService _audit;
        private readonly IListExporter _exporter;

        public CampaignSkipsController(ICampaignSkipService skips, IAuditService audit, IListExporter exporter)
        {
            _skips = skips;
            _audit = audit;
            _exporter = exporter;
        }

        /// <summary>How many were skipped, by reason (counts only).</summary>
        [HttpGet("summary")]
        public async Task<IActionResult> Summary(int campaignId, CancellationToken cancellationToken) =>
            ToActionResult(await _skips.GetSummaryAsync(campaignId, cancellationToken));

        [HttpGet]
        public async Task<IActionResult> List(int campaignId, [FromQuery] CampaignSkipQueryParameters query, CancellationToken cancellationToken)
        {
            var result = await _skips.GetPageAsync(campaignId, query, cancellationToken);
            if (result.Success && result.Data is { } page)
            {
                int narrowing = string.IsNullOrWhiteSpace(query.Reason) ? 0 : 1;
                await ReadAudit.RecordAsync(_audit, User, ReadAudit.ViewSkippedCandidates, "Campaign", campaignId,
                    ReadAudit.Describe(page.Page, page.Items.Count, page.TotalCount, narrowing, !string.IsNullOrWhiteSpace(query.Search)));
            }

            return ToActionResult(result);
        }

        /// <summary>The list, with the same filters, as an Excel file.</summary>
        [HttpGet("export")]
        [Authorize(Policy = AccessPolicies.DataExport)]
        public async Task<IActionResult> Export(int campaignId, [FromQuery] CampaignSkipQueryParameters query, CancellationToken cancellationToken)
        {
            ServiceResult<ExportPlan> plan = await _skips.PlanExportAsync(campaignId, query, cancellationToken);
            if (!plan.Success || plan.Data is null)
            {
                return ToActionResult(plan);
            }

            ServiceResult<int> sent = await _exporter.SendAsync(plan.Data, Response,
                what => ReadAudit.RecordAsync(_audit, User, ReadAudit.ExportSkippedCandidates, "Campaign", campaignId, what), cancellationToken);
            return sent.Success ? new EmptyResult() : ToActionResult(sent);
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
