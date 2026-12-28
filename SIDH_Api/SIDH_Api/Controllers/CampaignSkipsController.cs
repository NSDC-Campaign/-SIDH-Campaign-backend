using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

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

        public CampaignSkipsController(ICampaignSkipService skips, IAuditService audit)
        {
            _skips = skips;
            _audit = audit;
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

        /// <summary>The list as a CSV file that opens in Excel.</summary>
        [HttpGet("export")]
        [Authorize(Policy = AccessPolicies.DataExport)]
        public async Task<IActionResult> Export(int campaignId, [FromQuery] string? reason, CancellationToken cancellationToken)
        {
            ServiceResult<string> result = await _skips.ExportCsvAsync(campaignId, reason, GetUserId(), cancellationToken);
            if (!result.Success || result.Data is null)
            {
                return ToActionResult(result);
            }

            // A BOM so spreadsheet programs read the file as UTF-8.
            byte[] bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(result.Data)).ToArray();
            return File(bytes, "text/csv; charset=utf-8", $"campaign-{campaignId}-skipped-{DateTime.UtcNow:yyyyMMdd}.csv");
        }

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
