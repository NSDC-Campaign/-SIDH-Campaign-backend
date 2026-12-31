using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Common;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Interfaces
{
    /// <summary>One candidate a campaign did not contact, and why (see Helpers.SkipReason).</summary>
    public sealed record SkipEntry(string ReferenceId, string Reason, string? Detail = null, int? StateId = null);

    /// <summary>
    /// The candidates a campaign meant to contact but did not (dbo.CampaignSkips). Recorded by SMS sends and dialer
    /// pushes; read by the campaign page and the analytics page. Only those still not reached are shown: someone sent
    /// to later, or who answered the form, drops out by themselves.
    /// </summary>
    public interface ICampaignSkipService
    {
        /// <summary>
        /// Saves skips (one row per campaign and candidate; a newer reason replaces an older one). Never throws: a
        /// problem here is logged and must not stop a send.
        /// </summary>
        Task RecordAsync(int campaignId, string channel, IReadOnlyCollection<SkipEntry> skips, CancellationToken cancellationToken = default);

        Task<ServiceResult<CampaignSkipSummary>> GetSummaryAsync(int campaignId, CancellationToken cancellationToken = default);

        Task<ServiceResult<PagedResult<CampaignSkipRow>>> GetPageAsync(
            int campaignId, CampaignSkipQueryParameters query, CancellationToken cancellationToken = default);

        /// <summary>The list with the same filters, ready to be written as an Excel file (paging is ignored).</summary>
        Task<ServiceResult<ExportPlan>> PlanExportAsync(
            int campaignId, CampaignSkipQueryParameters query, CancellationToken cancellationToken = default);

        /// <summary>Skipped candidates still not reached, by reason, across these campaigns, optionally only these states (for the analytics page).</summary>
        Task<CampaignSkipSummary> CountByReasonAsync(
            IReadOnlyCollection<int> campaignIds, IReadOnlyCollection<int>? stateIds = null, CancellationToken cancellationToken = default);
    }
}
