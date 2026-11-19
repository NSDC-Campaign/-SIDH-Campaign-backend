using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Smartflo;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/campaigns")]
    [Authorize]
    public class CampaignsController : ControllerBase
    {
        private readonly ICampaignService _campaignService;
        private readonly ICampaignExecutionService _executionService;
        private readonly IOzonetelCampaignService _ozonetelService;
        private readonly ICampaignAudienceService _audienceService;
        private readonly IAuditService _audit;
        private readonly IDialerCampaignDirectory _dialerCampaigns;

        public CampaignsController(
            ICampaignService campaignService,
            ICampaignExecutionService executionService,
            IOzonetelCampaignService ozonetelService,
            ICampaignAudienceService audienceService,
            IAuditService audit,
            IDialerCampaignDirectory dialerCampaigns)
        {
            _campaignService = campaignService;
            _executionService = executionService;
            _ozonetelService = ozonetelService;
            _audienceService = audienceService;
            _audit = audit;
            _dialerCampaigns = dialerCampaigns;
        }

        /// <summary>
        /// The dialer campaigns created in the Smartflo portal, for the campaign form's picker. Always 200: when Smartflo is
        /// not set up or does not answer, "available" is false and the form falls back to typing the ID. Needs the same
        /// access as changing a campaign, since only the edit form uses it.
        /// </summary>
        [HttpGet("dialer-campaigns")]
        [Authorize(Policy = AccessPolicies.CampaignOperations)]
        public async Task<IActionResult> GetDialerCampaigns([FromQuery] bool refresh, CancellationToken cancellationToken)
        {
            DialerCampaignList list = await _dialerCampaigns.ListAsync(refresh, cancellationToken);
            return ToActionResult(ServiceResult<DialerCampaignList>.Ok(list, list.Reason ?? "Success"));
        }

        [HttpGet]
        public async Task<IActionResult> GetCampaigns([FromQuery] CampaignQueryParameters parameters, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.GetCampaignsAsync(parameters, cancellationToken));
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetCampaign(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.GetCampaignAsync(id, cancellationToken));
        }

        [HttpPost]
        public async Task<IActionResult> CreateCampaign([FromBody] CreateCampaignRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.CreateCampaignAsync(request, GetUserId(), cancellationToken));
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateCampaign(int id, [FromBody] UpdateCampaignRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.UpdateCampaignAsync(id, request, GetUserId(), cancellationToken));
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeleteCampaign(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.DeleteCampaignAsync(id, GetUserId(), cancellationToken));
        }

        [HttpPost("{id:int}/start")]
        public async Task<IActionResult> StartCampaign(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.StartCampaignAsync(id, GetUserId(), cancellationToken));
        }

        [HttpPost("{id:int}/stop")]
        public async Task<IActionResult> StopCampaign(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.StopCampaignAsync(id, GetUserId(), cancellationToken));
        }

        [HttpPost("{id:int}/schedule")]
        public async Task<IActionResult> ScheduleCampaign(int id, [FromBody] ScheduleCampaignRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.ScheduleCampaignAsync(id, request, GetUserId(), cancellationToken));
        }

        [HttpPost("{id:int}/retry")]
        public async Task<IActionResult> RetryCampaign(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.RetryCampaignAsync(id, GetUserId(), cancellationToken));
        }

        /// <summary>Fetches every SIDH candidate and sends via the campaign's channel.</summary>
        [HttpPost("{id:int}/execute")]
        public async Task<IActionResult> ExecuteCampaign(int id, [FromBody] ExecuteCampaignRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _executionService.ExecuteAsync(id, request ?? new ExecuteCampaignRequest(), GetUserId(), cancellationToken));
        }

        /// <summary>Generates encoded per-candidate form links without sending anything (for external campaign operators).</summary>
        [HttpPost("{id:int}/generate-links")]
        public async Task<IActionResult> GenerateFormLinks(int id, [FromBody] GenerateFormLinksRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _executionService.GenerateFormLinksAsync(id, request ?? new GenerateFormLinksRequest(), GetUserId(), cancellationToken));
        }

        /// <summary>Pushes the campaign's candidates (phone, reference ID and form links) to its dialer campaign. The old
        /// "push-to-ozonetel" route stays as an alias until every deployed front end uses the new one.</summary>
        [HttpPost("{id:int}/push-to-dialer")]
        [HttpPost("{id:int}/push-to-ozonetel")]
        public async Task<IActionResult> PushToOzonetel(int id, [FromBody] OzonetelPushRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ozonetelService.PushAsync(id, request ?? new OzonetelPushRequest(), GetUserId(), cancellationToken));
        }

        /// <summary>What a push would send — including earlier-campaign non-responders held back for review.</summary>
        [HttpPost("{id:int}/push-preview")]
        public async Task<IActionResult> GetPushPreview(int id, [FromBody] OzonetelPushRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ozonetelService.GetPushPreviewAsync(id, request ?? new OzonetelPushRequest(), cancellationToken));
        }

        /// <summary>
        /// Who a send on any channel would reach: the candidates included by default,
        /// plus those held back for review (already contacted by this campaign, or
        /// non-responders from an earlier one). Same rules as the send itself.
        /// </summary>
        /// <summary>
        /// How many candidates SIDH holds in the campaign's target states: a number only (no candidate details), read
        /// from SIDH's own total where it reports one, so the campaign page does not download the whole list for it.
        /// </summary>
        [HttpGet("{id:int}/candidate-count")]
        public async Task<IActionResult> GetCandidateCount(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _audienceService.GetCandidateCountAsync(id, cancellationToken));
        }

        /// <summary>
        /// One page of the campaign's audience for the candidate picker (names and masked phones), searchable by
        /// reference ID or name. Shows personal data, so it needs the candidate-directory permission as well as
        /// reporting, and every look is audited (how many rows were shown, never which).
        /// </summary>
        [HttpGet("{id:int}/candidates")]
        [Authorize(Policy = AccessPolicies.CandidateDirectory)]
        public async Task<IActionResult> GetCandidates(int id, [FromQuery] string? search, [FromQuery] int page = 1, [FromQuery] int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            ServiceResult<CampaignCandidatePage> result = await _audienceService.GetCandidatePageAsync(id, search, page, pageSize, cancellationToken);
            if (result.Success && result.Data is { } data)
            {
                int? userId = int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out int parsed) ? parsed : null;
                await _audit.LogAsync(userId, "ViewCampaignCandidates", "SidhCandidate", $"campaign {id}: {data.Items.Count} records",
                    CancellationToken.None);
            }

            return ToActionResult(result);
        }

        [HttpPost("{id:int}/audience-preview")]
        public async Task<IActionResult> GetAudiencePreview(int id, [FromBody] CampaignAudienceRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _audienceService.GetPreviewAsync(id, request ?? new CampaignAudienceRequest(), cancellationToken));
        }

        /// <summary>Dialer upload history for this campaign, newest first ("ozonetel-uploads" kept as an alias for now).</summary>
        [HttpGet("{id:int}/dialer-uploads")]
        [HttpGet("{id:int}/ozonetel-uploads")]
        public async Task<IActionResult> GetOzonetelUploads(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _ozonetelService.GetUploadsAsync(id, cancellationToken));
        }

        [HttpGet("{id:int}/dashboard")]
        public async Task<IActionResult> GetCampaignDashboard(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.GetDashboardAsync(id, cancellationToken));
        }

        [HttpGet("{id:int}/recipients")]
        public async Task<IActionResult> GetCampaignRecipients(int id, [FromQuery] CampaignRecipientQueryParameters parameters, CancellationToken cancellationToken)
        {
            var result = await _campaignService.GetRecipientsAsync(id, parameters, cancellationToken);

            // The recipient list is candidates' names and numbers: record who looked and how much
            // they were shown, never the search text (see ReadAudit).
            if (result.Success && result.Data is { } page)
            {
                int narrowing = (string.IsNullOrWhiteSpace(parameters.DeliveryStatus) ? 0 : 1)
                    + (parameters.FormSubmitted.HasValue ? 1 : 0);
                await ReadAudit.RecordAsync(_audit, User, ReadAudit.ViewCampaignRecipients, "Campaign", id,
                    ReadAudit.Describe(page.Page, page.Items.Count, page.TotalCount, narrowing,
                        !string.IsNullOrWhiteSpace(parameters.Search)));
            }

            return ToActionResult(result);
        }

        [HttpGet("{id:int}/history")]
        public async Task<IActionResult> GetCampaignHistory(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _campaignService.GetHistoryAsync(id, cancellationToken));
        }

        // ------------------------------------------------------------- Helpers
        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier)
                             ?? User.FindFirstValue("sub");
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
