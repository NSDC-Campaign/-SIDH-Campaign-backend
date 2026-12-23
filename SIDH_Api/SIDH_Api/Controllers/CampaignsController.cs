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
        private readonly IDialerPushService _dialerPush;
        private readonly ICampaignAudienceService _audienceService;
        private readonly IAuditService _audit;
        private readonly IDialerCampaignDirectory _dialerCampaigns;

        public CampaignsController(
            ICampaignService campaignService,
            ICampaignExecutionService executionService,
            IDialerPushService dialerPush,
            ICampaignAudienceService audienceService,
            IAuditService audit,
            IDialerCampaignDirectory dialerCampaigns)
        {
            _campaignService = campaignService;
            _executionService = executionService;
            _dialerPush = dialerPush;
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

        /// <summary>
        /// Background sending (SMS): records a run and returns at once; the server then sends to the whole audience in
        /// batches. The body carries the same audience choices as the review screen (Select all or ticked candidates,
        /// and the held-back candidates ticked back in).
        /// </summary>
        [HttpPost("{id:int}/runs")]
        public async Task<IActionResult> StartRun(int id, [FromBody] ExecuteCampaignRequest request,
            [FromServices] ICampaignRunService runs, CancellationToken cancellationToken)
        {
            return ToActionResult(await runs.StartAsync(id, request ?? new ExecuteCampaignRequest(), GetUserId(), cancellationToken));
        }

        /// <summary>The campaign's newest background send and its progress (null when it has none).</summary>
        [HttpGet("{id:int}/runs/current")]
        public async Task<IActionResult> GetCurrentRun(int id, [FromServices] ICampaignRunService runs, CancellationToken cancellationToken)
        {
            return ToActionResult(await runs.GetCurrentAsync(id, cancellationToken));
        }

        [HttpPost("{id:int}/runs/{runId:int}/pause")]
        public async Task<IActionResult> PauseRun(int id, int runId, [FromServices] ICampaignRunService runs, CancellationToken cancellationToken)
        {
            return ToActionResult(await runs.PauseAsync(id, runId, GetUserId(), cancellationToken));
        }

        [HttpPost("{id:int}/runs/{runId:int}/resume")]
        public async Task<IActionResult> ResumeRun(int id, int runId, [FromServices] ICampaignRunService runs, CancellationToken cancellationToken)
        {
            return ToActionResult(await runs.ResumeAsync(id, runId, GetUserId(), cancellationToken));
        }

        [HttpPost("{id:int}/runs/{runId:int}/stop")]
        public async Task<IActionResult> StopRun(int id, int runId, [FromServices] ICampaignRunService runs, CancellationToken cancellationToken)
        {
            return ToActionResult(await runs.StopAsync(id, runId, GetUserId(), cancellationToken));
        }

        /// <summary>How many people an SMS send reaches in each language, for the same request as the send. Sends nothing.</summary>
        [HttpPost("{id:int}/sms-count")]
        public async Task<IActionResult> CountSms(int id, [FromBody] ExecuteCampaignRequest request,
            [FromServices] ICampaignRunService runs, CancellationToken cancellationToken)
        {
            return ToActionResult(await runs.CountAsync(id, request ?? new ExecuteCampaignRequest(), cancellationToken));
        }

        /// <summary>What an SMS campaign will send (the message in each language) and anything that stops it. Sends nothing.</summary>
        [HttpGet("{id:int}/sms-check")]
        public async Task<IActionResult> CheckSms(int id, [FromServices] ICampaignSmsFileService files, CancellationToken cancellationToken)
        {
            return ToActionResult(await files.CheckAsync(id, cancellationToken));
        }

        /// <summary>Sends the campaign's own SMS, with a working form link, to one number. The number is not saved.</summary>
        [HttpPost("{id:int}/test-sms")]
        public async Task<IActionResult> SendTestSms(int id, [FromBody] SendTestSmsRequest request,
            [FromServices] ICampaignSmsFileService files, CancellationToken cancellationToken)
        {
            return ToActionResult(await files.SendTestAsync(id, request.MobileNumber, request.Language, GetUserId(), cancellationToken));
        }

        /// <summary>
        /// The operator's answer for a file whose upload had no clear answer, after checking the Tata Tele portal: it was
        /// sent, or it was not and must be sent again.
        /// </summary>
        [HttpPost("{id:int}/runs/{runId:int}/files/{fileId:int}/resolve")]
        public async Task<IActionResult> ResolveSmsFile(int id, int runId, int fileId, [FromBody] ResolveSmsFileRequest request,
            [FromServices] ICampaignSmsFileService files, CancellationToken cancellationToken)
        {
            return ToActionResult(await files.ResolveAsync(id, runId, fileId, request.WasSent == true, GetUserId(), cancellationToken));
        }

        /// <summary>Generates encoded per-candidate form links without sending anything (for external campaign operators).</summary>
        [HttpPost("{id:int}/generate-links")]
        public async Task<IActionResult> GenerateFormLinks(int id, [FromBody] GenerateFormLinksRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _executionService.GenerateFormLinksAsync(id, request ?? new GenerateFormLinksRequest(), GetUserId(), cancellationToken));
        }

        /// <summary>Pushes the campaign's candidates (phone, reference ID and form links) to its dialer campaign.</summary>
        [HttpPost("{id:int}/push-to-dialer")]
        public async Task<IActionResult> PushToDialer(int id, [FromBody] DialerPushRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _dialerPush.PushAsync(id, request ?? new DialerPushRequest(), GetUserId(), cancellationToken));
        }

        /// <summary>What a push would send — including earlier-campaign non-responders held back for review.</summary>
        [HttpPost("{id:int}/push-preview")]
        public async Task<IActionResult> GetPushPreview(int id, [FromBody] DialerPushRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _dialerPush.GetPushPreviewAsync(id, request ?? new DialerPushRequest(), cancellationToken));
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

        /// <summary>
        /// One page of the review's "didn't respond to an earlier campaign" group (6 by default), searchable by
        /// reference ID or name. The same data as the preview's names (no phone numbers); each look is audited by count.
        /// </summary>
        [HttpPost("{id:int}/audience-preview/pending")]
        public async Task<IActionResult> GetPendingPage(int id, [FromBody] HeldBackPageRequest request, CancellationToken cancellationToken)
        {
            ServiceResult<HeldBackPage> result = await _audienceService.GetPendingPageAsync(id, request ?? new HeldBackPageRequest(), cancellationToken);
            if (result.Success && result.Data is { Items.Count: > 0 } data)
            {
                int? userId = int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out int parsed) ? parsed : null;
                await _audit.LogAsync(userId, "ViewHeldBackCandidates", "SidhCandidate", $"campaign {id}: {data.Items.Count} records",
                    CancellationToken.None);
            }

            return ToActionResult(result);
        }

        [HttpPost("{id:int}/audience-preview")]
        public async Task<IActionResult> GetAudiencePreview(int id, [FromBody] CampaignAudienceRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _audienceService.GetPreviewAsync(id, request ?? new CampaignAudienceRequest(), cancellationToken));
        }

        /// <summary>Dialer upload history for this campaign, newest first.</summary>
        [HttpGet("{id:int}/dialer-uploads")]
        public async Task<IActionResult> GetDialerUploads(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _dialerPush.GetUploadsAsync(id, cancellationToken));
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
