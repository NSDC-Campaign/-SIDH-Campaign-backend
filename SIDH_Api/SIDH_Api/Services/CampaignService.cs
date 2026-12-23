using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Common;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Campaign lifecycle and reporting. Owns create/update/delete, the
    /// start/stop/schedule/retry state machine, per-campaign analytics, recipient
    /// listing and change history — all audited, returning DTOs only.
    /// </summary>
    public class CampaignService : ICampaignService
    {
        private const string EntityName = "Campaign";

        /// <summary>Backstop when walking a follow-up series' ancestry.</summary>
        private const int MaxSeriesDepth = 50;

        private readonly SidhContext _db;
        private readonly IAuditService _audit;
        private readonly AppSettings _app;
        private readonly ILogger<CampaignService> _logger;

        public CampaignService(
            SidhContext db, IAuditService audit, IOptions<AppSettings> app, ILogger<CampaignService> logger)
        {
            _db = db;
            _audit = audit;
            _app = app.Value;
            _logger = logger;
        }

        public async Task<ServiceResult<PagedResult<CampaignSummaryResponse>>> GetCampaignsAsync(
            CampaignQueryParameters parameters, CancellationToken cancellationToken = default)
        {
            IQueryable<Campaign> query = _db.Campaigns.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(parameters.Search))
            {
                string term = parameters.Search.Trim();
                query = query.Where(c => c.CampaignName.Contains(term));
            }

            if (!string.IsNullOrWhiteSpace(parameters.Status))
            {
                string status = parameters.Status.Trim();
                query = query.Where(c => c.Status == status);
            }

            if (!string.IsNullOrWhiteSpace(parameters.Channel))
            {
                string channel = parameters.Channel.Trim();
                query = query.Where(c => c.Channel == channel);
            }

            if (parameters.CreatedBy is int createdBy)
            {
                query = query.Where(c => c.CreatedBy == createdBy);
            }

            if (parameters.FromDate is DateTime from)
            {
                query = query.Where(c => c.CreatedDate >= from);
            }

            if (parameters.ToDate is DateTime to)
            {
                query = query.Where(c => c.CreatedDate <= to);
            }

            int totalCount = await query.CountAsync(cancellationToken);

            query = ApplyCampaignSort(query, parameters);

            List<CampaignSummaryResponse> items = await query
                .Skip((parameters.Page - 1) * parameters.PageSize)
                .Take(parameters.PageSize)
                .Select(c => new CampaignSummaryResponse
                {
                    CampaignId = c.CampaignId,
                    CampaignName = c.CampaignName,
                    Channel = c.Channel,
                    Status = c.Status,
                    CreatedBy = c.CreatedBy,
                    CreatedByName = c.CreatedByNavigation != null ? c.CreatedByNavigation.UserName : null,
                    FormId = c.FormId,
                    SourceCampaignId = c.SourceCampaignId,
                    SourceCampaignName = c.SourceCampaign != null ? c.SourceCampaign.CampaignName : null,
                    AudienceMode = c.AudienceMode ?? CampaignAudience.All,
                    LawfulBasis = c.LawfulBasis,
                    MessageClass = c.MessageClass,
                    Purpose = c.Purpose,
                    CreatedDate = c.CreatedDate,
                    RecipientCount = c.CampaignRecipients.Count,
                })
                .ToListAsync(cancellationToken);

            var paged = new PagedResult<CampaignSummaryResponse>(items, parameters.Page, parameters.PageSize, totalCount);
            return ServiceResult<PagedResult<CampaignSummaryResponse>>.Ok(paged);
        }

        public async Task<ServiceResult<CampaignDetailResponse>> GetCampaignAsync(
            int campaignId, CancellationToken cancellationToken = default)
        {
            CampaignDetailResponse? detail = await BuildDetailAsync(campaignId, cancellationToken);
            return detail is null
                ? ServiceResult<CampaignDetailResponse>.Fail("Campaign not found.", StatusCodes.Status404NotFound)
                : ServiceResult<CampaignDetailResponse>.Ok(detail);
        }

        public async Task<ServiceResult<CampaignDetailResponse>> CreateCampaignAsync(
            CreateCampaignRequest request, int userId, CancellationToken cancellationToken = default)
        {
            string? channel = CampaignChannel.NormalizeSelectable(request.Channel);
            if (channel is null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    $"Channel must be one of: {string.Join(", ", CampaignChannel.Selectable)}.", StatusCodes.Status400BadRequest);
            }

            if (request.FormId is not int newFormId)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    "A form must be selected for the campaign.", StatusCodes.Status400BadRequest);
            }

            if (!await _db.Forms.AnyAsync(f => f.FormId == newFormId, cancellationToken))
            {
                return ServiceResult<CampaignDetailResponse>.Fail("The selected form does not exist.", StatusCodes.Status400BadRequest);
            }

            if (request.SmsTemplateId is int newTemplateId && !await _db.SmsTemplateMasters.AnyAsync(t => t.TemplateId == newTemplateId, cancellationToken))
            {
                return ServiceResult<CampaignDetailResponse>.Fail("The selected SMS template does not exist.", StatusCodes.Status400BadRequest);
            }

            (string? seriesError, SeriesPlan plan) = await ResolveSeriesAsync(request, campaignId: null, cancellationToken);
            if (seriesError is not null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(seriesError, StatusCodes.Status400BadRequest);
            }

            (string? basisError, string lawfulBasis, string messageClass) = ResolveBasis(
                request.LawfulBasis, request.MessageClass, CampaignBasis.NotStated, CampaignBasis.Service);
            if (basisError is not null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(basisError, StatusCodes.Status400BadRequest);
            }

            List<int> stateIds = await ValidStateIdsAsync(request.StateIds, cancellationToken);
            List<string> languageCodes = await ValidLanguageCodesAsync(request.LanguageCodes, cancellationToken);
            (string? smsError, List<CampaignSmsTemplate> smsTemplates) = await ResolveSmsTemplatesAsync(
                channel, request.SmsTemplates, request.SmsTemplateId, stateIds, languageCodes, existing: null, cancellationToken);
            if (smsError is not null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(smsError, StatusCodes.Status400BadRequest);
            }

            var campaign = new Campaign
            {
                LawfulBasis = lawfulBasis,
                MessageClass = messageClass,
                Purpose = ClipPurpose(request.Purpose),
                CampaignName = request.CampaignName.Trim(),
                Channel = channel,
                Status = CampaignStatus.Draft,
                CreatedBy = userId > 0 ? userId : null,
                CreatedDate = DateTime.UtcNow,
                FormId = request.FormId,
                SmsTemplateId = smsTemplates.FirstOrDefault()?.TemplateId ?? request.SmsTemplateId,
                CampaignSmsTemplates = smsTemplates,
                DialerCampaignName = string.IsNullOrWhiteSpace(request.DialerCampaignName)
                    ? null
                    : request.DialerCampaignName.Trim(),
                SourceCampaignId = plan.SourceCampaignId,
                RootCampaignId = plan.RootCampaignId,
                AudienceMode = plan.AudienceMode,
                IncludeNewCandidates = plan.IncludeNewCandidates,
                CampaignStates = stateIds.Select(id => new CampaignState { StateId = id }).ToList(),
                CampaignLanguages = languageCodes.Select(code => new CampaignLanguage { LanguageCode = code }).ToList(),
            };

            _db.Campaigns.Add(campaign);
            await _db.SaveChangesAsync(cancellationToken);

            // A standalone campaign heads its own series, which needs the identity the
            // insert just assigned — hence the second save rather than a computed read.
            if (campaign.RootCampaignId is null)
            {
                campaign.RootCampaignId = campaign.CampaignId;
                await _db.SaveChangesAsync(cancellationToken);
            }

            await _audit.LogAsync(userId, "CreateCampaign", EntityName, campaign.CampaignId.ToString(), cancellationToken,
                detail: $"basis {lawfulBasis}; class {messageClass}");

            CampaignDetailResponse detail = (await BuildDetailAsync(campaign.CampaignId, cancellationToken))!;
            return ServiceResult<CampaignDetailResponse>.Ok(detail, "Campaign created.");
        }

        public async Task<ServiceResult<CampaignDetailResponse>> UpdateCampaignAsync(
            int campaignId, UpdateCampaignRequest request, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            if (!CampaignStatus.Allows(CampaignStatus.EditableFrom, campaign.Status))
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    $"A campaign in status '{campaign.Status}' cannot be edited.", StatusCodes.Status409Conflict);
            }

            // Selectable channels for anything new; a campaign created on a retired
            // channel (IVRS / Form) may also keep its own value, so it stays editable.
            string? channel = CampaignChannel.NormalizeSelectable(request.Channel)
                ?? (string.Equals(campaign.Channel, request.Channel, StringComparison.OrdinalIgnoreCase)
                    ? campaign.Channel
                    : null);
            if (channel is null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    $"Channel must be one of: {string.Join(", ", CampaignChannel.Selectable)}.", StatusCodes.Status400BadRequest);
            }

            if (request.FormId is not int editFormId)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    "A form must be selected for the campaign.", StatusCodes.Status400BadRequest);
            }

            if (!await _db.Forms.AnyAsync(f => f.FormId == editFormId, cancellationToken))
            {
                return ServiceResult<CampaignDetailResponse>.Fail("The selected form does not exist.", StatusCodes.Status400BadRequest);
            }

            if (request.SmsTemplateId is int editTemplateId && !await _db.SmsTemplateMasters.AnyAsync(t => t.TemplateId == editTemplateId, cancellationToken))
            {
                return ServiceResult<CampaignDetailResponse>.Fail("The selected SMS template does not exist.", StatusCodes.Status400BadRequest);
            }

            (string? seriesError, SeriesPlan plan) = await ResolveSeriesAsync(request, campaignId, cancellationToken);
            if (seriesError is not null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(seriesError, StatusCodes.Status400BadRequest);
            }

            // The follow-up rule is frozen once candidates have been pushed: this
            // campaign's own recipient list was built from the old rule, and the
            // series funnel is read back through it.
            bool audienceChanged =
                plan.SourceCampaignId != campaign.SourceCampaignId
                || !string.Equals(plan.AudienceMode, campaign.AudienceMode ?? CampaignAudience.All, StringComparison.OrdinalIgnoreCase)
                || plan.IncludeNewCandidates != campaign.IncludeNewCandidates;

            if (audienceChanged
                && await _db.CampaignRecipients.AnyAsync(r => r.CampaignId == campaignId, cancellationToken))
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    "This campaign has already been pushed, so its follow-up rule can no longer be changed. Create a new follow-up campaign instead.",
                    StatusCodes.Status409Conflict);
            }

            (string? basisError, string lawfulBasis, string messageClass) = ResolveBasis(
                request.LawfulBasis, request.MessageClass, campaign.LawfulBasis, campaign.MessageClass);
            if (basisError is not null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(basisError, StatusCodes.Status400BadRequest);
            }

            List<int> stateIds = await ValidStateIdsAsync(request.StateIds, cancellationToken);
            List<string> languageCodes = await ValidLanguageCodesAsync(request.LanguageCodes, cancellationToken);
            (string? smsError, List<CampaignSmsTemplate> smsTemplates) = await ResolveSmsTemplatesAsync(
                channel, request.SmsTemplates, request.SmsTemplateId, stateIds, languageCodes, campaign, cancellationToken);
            if (smsError is not null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(smsError, StatusCodes.Status400BadRequest);
            }

            // Half the people must not get one message and half another.
            int? smsTemplateId = smsTemplates.FirstOrDefault()?.TemplateId ?? request.SmsTemplateId;
            List<CampaignSmsTemplate> currentTemplates = await _db.CampaignSmsTemplates
                .Where(t => t.CampaignId == campaignId).ToListAsync(cancellationToken);
            bool templatesChanged = !currentTemplates.Select(t => (t.Language.Trim(), t.TemplateId)).ToHashSet()
                .SetEquals(smsTemplates.Select(t => (t.Language, t.TemplateId)));
            bool messageChanged = campaign.SmsTemplateId != smsTemplateId || templatesChanged
                || !string.Equals(campaign.Channel, channel, StringComparison.OrdinalIgnoreCase);
            if (messageChanged && await _db.CampaignRuns.AnyAsync(
                    r => r.CampaignId == campaignId && CampaignRunStatus.Active.Contains(r.Status), cancellationToken))
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    "This campaign is being sent, so its channel, languages and SMS templates cannot be changed. Stop the send first.",
                    StatusCodes.Status409Conflict);
            }

            bool basisChanged = lawfulBasis != campaign.LawfulBasis || messageClass != campaign.MessageClass;
            campaign.LawfulBasis = lawfulBasis;
            campaign.MessageClass = messageClass;
            if (request.Purpose is not null)
            {
                campaign.Purpose = ClipPurpose(request.Purpose);
            }

            campaign.CampaignName = request.CampaignName.Trim();
            campaign.Channel = channel;
            campaign.FormId = request.FormId;
            campaign.SmsTemplateId = smsTemplateId;
            if (templatesChanged)
            {
                foreach (CampaignSmsTemplate gone in currentTemplates.Where(t => smsTemplates.All(n => n.Language != t.Language.Trim())))
                {
                    _db.CampaignSmsTemplates.Remove(gone);
                }

                foreach (CampaignSmsTemplate wanted in smsTemplates)
                {
                    CampaignSmsTemplate? row = currentTemplates.FirstOrDefault(t => t.Language.Trim() == wanted.Language);
                    if (row is null)
                    {
                        wanted.CampaignId = campaignId;
                        _db.CampaignSmsTemplates.Add(wanted);
                    }
                    else
                    {
                        row.TemplateId = wanted.TemplateId;
                    }
                }
            }

            campaign.DialerCampaignName = string.IsNullOrWhiteSpace(request.DialerCampaignName)
                ? null
                : request.DialerCampaignName.Trim();
            campaign.SourceCampaignId = plan.SourceCampaignId;
            campaign.RootCampaignId = plan.RootCampaignId ?? campaign.CampaignId;
            campaign.AudienceMode = plan.AudienceMode;
            campaign.IncludeNewCandidates = plan.IncludeNewCandidates;

            // Replace the campaign's target states.
            List<CampaignState> existingStates = await _db.CampaignStates
                .Where(cs => cs.CampaignId == campaignId).ToListAsync(cancellationToken);
            _db.CampaignStates.RemoveRange(existingStates);
            foreach (int stateId in stateIds)
            {
                _db.CampaignStates.Add(new CampaignState { CampaignId = campaignId, StateId = stateId });
            }

            // Replace the target languages, unless the request leaves them out (an older screen): then they stay.
            // With SMS templates they were checked above together with the states, so they are always replaced.
            if (request.LanguageCodes is not null || smsTemplates.Count > 0)
            {
                List<CampaignLanguage> existingLanguages = await _db.CampaignLanguages
                    .Where(cl => cl.CampaignId == campaignId).ToListAsync(cancellationToken);
                _db.CampaignLanguages.RemoveRange(existingLanguages);
                foreach (string code in languageCodes)
                {
                    _db.CampaignLanguages.Add(new CampaignLanguage { CampaignId = campaignId, LanguageCode = code });
                }
            }

            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "UpdateCampaign", EntityName, campaignId.ToString(), cancellationToken,
                detail: basisChanged ? $"basis {lawfulBasis}; class {messageClass} (changed)" : null);

            CampaignDetailResponse detail = (await BuildDetailAsync(campaignId, cancellationToken))!;
            return ServiceResult<CampaignDetailResponse>.Ok(detail, "Campaign updated.");
        }

        public async Task<ServiceResult<string>> DeleteCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<string>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            if (!CampaignStatus.Allows(CampaignStatus.DeletableFrom, campaign.Status))
            {
                return ServiceResult<string>.Fail(
                    $"A campaign in status '{campaign.Status}' cannot be deleted.", StatusCodes.Status409Conflict);
            }

            // Guard referential integrity: logs/recipients reference the campaign (non-null FK).
            bool hasActivity = await _db.CampaignRecipients.AnyAsync(r => r.CampaignId == campaignId, cancellationToken)
                || await _db.Smslogs.AnyAsync(s => s.CampaignId == campaignId, cancellationToken)
                || await _db.WhatsAppLogs.AnyAsync(w => w.CampaignId == campaignId, cancellationToken)
                || await _db.Ivrslogs.AnyAsync(i => i.CampaignId == campaignId, cancellationToken)
                || await _db.DialerCalls.AnyAsync(d => d.CampaignId == campaignId, cancellationToken)
                || await _db.FormResponses.AnyAsync(f => f.CampaignId == campaignId, cancellationToken)
                || await _db.CampaignRuns.AnyAsync(r => r.CampaignId == campaignId, cancellationToken);

            if (hasActivity)
            {
                return ServiceResult<string>.Fail(
                    "Cannot delete a campaign that has recipients or channel activity.", StatusCodes.Status409Conflict);
            }

            // A test SMS leaves only its stand-in recipients, which are no reason to keep the campaign.
            await _db.CampaignRecipients.IgnoreQueryFilters()
                .Where(r => r.CampaignId == campaignId && r.ReferenceId.StartsWith(TestRecipient.Prefix))
                .ExecuteDeleteAsync(cancellationToken);
            _db.Campaigns.Remove(campaign);
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "DeleteCampaign", EntityName, campaignId.ToString(), cancellationToken);
            return ServiceResult<string>.Ok("Campaign deleted.", "Campaign deleted.");
        }

        public Task<ServiceResult<CampaignDetailResponse>> StartCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default) =>
            TransitionAsync(campaignId, userId, CampaignStatus.StartableFrom, CampaignStatus.Running,
                "StartCampaign", "start", cancellationToken);

        public Task<ServiceResult<CampaignDetailResponse>> StopCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default) =>
            TransitionAsync(campaignId, userId, CampaignStatus.StoppableFrom, CampaignStatus.Stopped,
                "StopCampaign", "stop", cancellationToken);

        public Task<ServiceResult<CampaignDetailResponse>> RetryCampaignAsync(
            int campaignId, int userId, CancellationToken cancellationToken = default) =>
            TransitionAsync(campaignId, userId, CampaignStatus.RetryableFrom, CampaignStatus.Running,
                "RetryCampaign", "retry", cancellationToken);

        public async Task<ServiceResult<CampaignDetailResponse>> ScheduleCampaignAsync(
            int campaignId, ScheduleCampaignRequest request, int userId, CancellationToken cancellationToken = default)
        {
            if (request.ScheduledDate <= DateTime.UtcNow)
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    "The scheduled date must be in the future.", StatusCodes.Status400BadRequest);
            }

            // Note: the schema has no scheduled-date column, so only the status
            // transition is persisted; the requested time is captured in the audit trail.
            return await TransitionAsync(campaignId, userId, CampaignStatus.SchedulableFrom, CampaignStatus.Scheduled,
                $"ScheduleCampaign@{request.ScheduledDate:O}", "schedule", cancellationToken);
        }

        public async Task<ServiceResult<CampaignDashboardResponse>> GetDashboardAsync(
            int campaignId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignDashboardResponse>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            long recipientCount = await _db.CampaignRecipients.LongCountAsync(r => r.CampaignId == campaignId, cancellationToken);

            // "Responded" means answered the survey, not merely submitted: an
            // interaction closed as a wrong number reaches FormResponses too, and
            // counting it here would inflate every response rate (clause 7).
            long formSubmitted = await _db.CampaignRecipients.LongCountAsync(
                r => r.CampaignId == campaignId
                     && r.FormSubmitted
                     && _db.FormResponses.Any(f => f.CampaignId == r.CampaignId
                                                   && f.ReferenceId == r.ReferenceId
                                                   && f.Disposition == ResponseDisposition.Completed),
                cancellationToken);

            long smsCount = await _db.Smslogs.LongCountAsync(s => s.CampaignId == campaignId, cancellationToken);
            long whatsAppCount = await _db.WhatsAppLogs.LongCountAsync(w => w.CampaignId == campaignId, cancellationToken);
            long ivrsCount = await _db.Ivrslogs.LongCountAsync(i => i.CampaignId == campaignId, cancellationToken);
            long formResponseCount = await _db.FormResponses.LongCountAsync(
                f => f.CampaignId == campaignId && f.Disposition == ResponseDisposition.Completed, cancellationToken);

            List<CampaignBreakdownItem> closedByDisposition = await _db.FormResponses.AsNoTracking()
                .Where(f => f.CampaignId == campaignId
                            && f.Disposition != null
                            && f.Disposition != ResponseDisposition.Completed)
                .GroupBy(f => f.Disposition!)
                .Select(g => new CampaignBreakdownItem { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync(cancellationToken);

            long formClosedCount = closedByDisposition.Sum(x => x.Value);

            long deliveredSms = await _db.Smslogs.LongCountAsync(
                s => s.CampaignId == campaignId && s.DeliveryStatus == "Delivered", cancellationToken);
            long deliveredWhatsApp = await _db.WhatsAppLogs.LongCountAsync(
                w => w.CampaignId == campaignId && (w.DeliveryStatus == "Delivered" || w.DeliveryStatus == "Read"), cancellationToken);
            long deliverable = smsCount + whatsAppCount;
            long delivered = deliveredSms + deliveredWhatsApp;

            List<CampaignBreakdownItem> recipientsByStatus = await _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.CampaignId == campaignId)
                .GroupBy(r => r.DeliveryStatus ?? "Unknown")
                .Select(g => new CampaignBreakdownItem { Label = g.Key, Value = (long)g.Count() })
                .ToListAsync(cancellationToken);

            // People, not messages: for SMS there is no delivery report, so these two and the responses are what is known.
            long submittedPeople = await _db.CampaignRecipients.LongCountAsync(
                r => r.CampaignId == campaignId && r.SentDate != null, cancellationToken);
            long openedPeople = await _db.FormOpens.Where(o => o.CampaignId == campaignId)
                .Select(o => o.ReferenceId).Distinct().LongCountAsync(cancellationToken);

            List<CampaignHistoryEntry> recentHistory = await HistoryQuery(campaignId).Take(10).ToListAsync(cancellationToken);

            // Agents' dialer calls (agent-assisted campaigns): how they ended and what the agents recorded.
            var dialerCalls = await _db.DialerCalls.AsNoTracking()
                .Where(d => d.CampaignId == campaignId)
                .GroupBy(d => new { d.Disposition, d.CallStatus, d.Answered })
                .Select(g => new { g.Key.Disposition, g.Key.CallStatus, g.Key.Answered, Count = (long)g.Count() })
                .ToListAsync(cancellationToken);

            long wrongNumbersFlagged = await _db.NumberFlags.LongCountAsync(
                f => f.CampaignId == campaignId && f.ClearedDate == null, cancellationToken);

            var response = new CampaignDashboardResponse
            {
                CampaignId = campaign.CampaignId,
                CampaignName = campaign.CampaignName,
                Channel = campaign.Channel,
                Status = campaign.Status,
                RecipientCount = recipientCount,
                SmsCount = smsCount,
                WhatsAppCount = whatsAppCount,
                IvrsCount = ivrsCount,
                FormResponseCount = formResponseCount,
                DeliveredCount = delivered,
                DeliveryRate = Percent(delivered, deliverable),
                SubmittedCount = submittedPeople,
                FormOpenedCount = openedPeople,
                FormSubmittedCount = formSubmitted,
                FormSubmissionRate = Percent(formSubmitted, recipientCount),
                FormClosedCount = formClosedCount,
                ClosedByDisposition = closedByDisposition.OrderByDescending(x => x.Value).ToList(),
                RecipientsByStatus = recipientsByStatus.OrderByDescending(x => x.Value).ToList(),
                MessagesByChannel = new List<CampaignBreakdownItem>
                {
                    new() { Label = "SMS", Value = smsCount },
                    new() { Label = "WhatsApp", Value = whatsAppCount },
                    new() { Label = "IVRS", Value = ivrsCount },
                },
                DialerCallCount = dialerCalls.Sum(d => d.Count),
                DialerAnsweredCount = dialerCalls.Where(d => d.Answered).Sum(d => d.Count),
                DialerCallsByDisposition = dialerCalls
                    .GroupBy(d => string.IsNullOrWhiteSpace(d.Disposition) ? "No disposition" : d.Disposition.Trim(), StringComparer.OrdinalIgnoreCase)
                    .Select(g => new CampaignBreakdownItem { Label = g.Key, Value = g.Sum(d => d.Count) })
                    .OrderByDescending(x => x.Value)
                    .ToList(),
                DialerCallsByOutcome = dialerCalls
                    .GroupBy(d => d.Answered ? IvrsCallStatus.Completed : d.CallStatus ?? "Unknown", StringComparer.OrdinalIgnoreCase)
                    .Select(g => new CampaignBreakdownItem { Label = g.Key, Value = g.Sum(d => d.Count) })
                    .OrderByDescending(x => x.Value)
                    .ToList(),
                WrongNumbersFlagged = wrongNumbersFlagged,
                RecentHistory = recentHistory,
            };

            return ServiceResult<CampaignDashboardResponse>.Ok(response);
        }

        public async Task<ServiceResult<PagedResult<CampaignRecipientResponse>>> GetRecipientsAsync(
            int campaignId, CampaignRecipientQueryParameters parameters, CancellationToken cancellationToken = default)
        {
            bool exists = await _db.Campaigns.AnyAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (!exists)
            {
                return ServiceResult<PagedResult<CampaignRecipientResponse>>.Fail(
                    "Campaign not found.", StatusCodes.Status404NotFound);
            }

            IQueryable<CampaignRecipient> query = _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.CampaignId == campaignId);

            if (!string.IsNullOrWhiteSpace(parameters.Search))
            {
                string term = parameters.Search.Trim();
                query = query.Where(r => r.ReferenceId.Contains(term));
            }

            if (!string.IsNullOrWhiteSpace(parameters.DeliveryStatus))
            {
                string status = parameters.DeliveryStatus.Trim();
                query = query.Where(r => r.DeliveryStatus == status);
            }

            if (parameters.FormSubmitted is bool submitted)
            {
                query = query.Where(r => r.FormSubmitted == submitted);
            }

            int totalCount = await query.CountAsync(cancellationToken);

            query = ApplyRecipientSort(query, parameters);

            // The stored code is only the payload, not the full link,
            // so the public URL is composed here. Without a configured
            // base URL there is no URL to report, and a bare code shown as a "form
            // URL" would mislead, so it stays null.
            string? linkBase = string.IsNullOrWhiteSpace(_app.PublicBaseUrl)
                ? null
                : $"{_app.PublicBaseUrl.TrimEnd('/')}/form/";

            List<CampaignRecipientResponse> items = await query
                .Skip((parameters.Page - 1) * parameters.PageSize)
                .Take(parameters.PageSize)
                .Select(r => new CampaignRecipientResponse
                {
                    CampaignRecipientId = r.CampaignRecipientId,
                    CampaignId = r.CampaignId,
                    ReferenceId = r.ReferenceId,
                    DeliveryStatus = r.DeliveryStatus,
                    FormSubmitted = r.FormSubmitted,
                    SentDate = r.SentDate,
                    DeliveredDate = r.DeliveredDate,
                    SubmittedDate = r.SubmittedDate,
                    // Only the code for now; turned into the link below.
                    FormUrl = linkBase == null ? null : r.FormLinkCode,
                })
                .ToListAsync(cancellationToken);

            // A short code shows as the short link when App:ShortLinkBase is set (nsdcpmkvy4.in/f/k7m2xq9bh4tw), like in SMS;
            // an encrypted code as {PublicBaseUrl}/form/{code}.
            foreach (CampaignRecipientResponse item in items.Where(i => i.FormUrl != null))
            {
                item.FormUrl = TemplateVariables.FormLinkUrl(_app.PublicBaseUrl, _app.ShortLinkBase, item.FormUrl!);
            }

            await AddDevicesAsync(campaignId, items, cancellationToken);

            var paged = new PagedResult<CampaignRecipientResponse>(items, parameters.Page, parameters.PageSize, totalCount);
            return ServiceResult<PagedResult<CampaignRecipientResponse>>.Ok(paged);
        }

        /// <summary>
        /// Fills in, for one page of recipients, the devices each opened their link on and the device their latest form
        /// was filled on ("Agent" when an agent filled it in). Two small queries keyed on the page's reference IDs.
        /// </summary>
        private async Task AddDevicesAsync(int campaignId, List<CampaignRecipientResponse> items, CancellationToken cancellationToken)
        {
            if (items.Count == 0)
            {
                return;
            }

            List<string> refs = items.Select(i => i.ReferenceId).Distinct().ToList();

            var opens = new List<(string ReferenceId, string DeviceGroup, int OpenCount)>();
            try
            {
                opens = (await _db.FormOpens.AsNoTracking()
                    .Where(o => o.CampaignId == campaignId && refs.Contains(o.ReferenceId))
                    .Select(o => new { o.ReferenceId, o.DeviceGroup, o.OpenCount })
                    .ToListAsync(cancellationToken))
                    .Select(o => (o.ReferenceId, o.DeviceGroup, o.OpenCount))
                    .ToList();
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
            {
                // Scripts/2026-12-09_FormOpens.sql not run yet: no opens to show.
            }

            var fills = await _db.FormResponses.AsNoTracking()
                .Where(r => r.CampaignId == campaignId && refs.Contains(r.ReferenceId))
                .Select(r => new { r.ReferenceId, r.SubmittedBy, r.UserAgent, r.SubmittedDate })
                .ToListAsync(cancellationToken);

            var opensByRef = opens.GroupBy(o => o.ReferenceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            var latestFill = fills.GroupBy(f => f.ReferenceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.OrderByDescending(f => f.SubmittedDate).First(), StringComparer.OrdinalIgnoreCase);

            foreach (CampaignRecipientResponse item in items)
            {
                if (opensByRef.TryGetValue(item.ReferenceId, out var theirOpens))
                {
                    item.OpenedOn = string.Join(", ", DeviceGroup.All.Where(g => theirOpens.Any(o => o.DeviceGroup == g)));
                    item.OpenCount = theirOpens.Sum(o => o.OpenCount);
                }

                if (latestFill.TryGetValue(item.ReferenceId, out var fill))
                {
                    item.FilledOn = DeviceGroup.OfSubmission(fill.SubmittedBy, fill.UserAgent);
                }
            }
        }

        public async Task<ServiceResult<IReadOnlyList<CampaignHistoryEntry>>> GetHistoryAsync(
            int campaignId, CancellationToken cancellationToken = default)
        {
            bool exists = await _db.Campaigns.AnyAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (!exists)
            {
                return ServiceResult<IReadOnlyList<CampaignHistoryEntry>>.Fail(
                    "Campaign not found.", StatusCodes.Status404NotFound);
            }

            List<CampaignHistoryEntry> history = await HistoryQuery(campaignId).Take(100).ToListAsync(cancellationToken);
            return ServiceResult<IReadOnlyList<CampaignHistoryEntry>>.Ok(history);
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>Shared state-machine transition with a status guard, audit and detail re-read.</summary>
        private async Task<ServiceResult<CampaignDetailResponse>> TransitionAsync(
            int campaignId, int userId, string[] allowedFrom, string toStatus,
            string auditAction, string verb, CancellationToken cancellationToken)
        {
            Campaign? campaign = await _db.Campaigns.FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignDetailResponse>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            if (!CampaignStatus.Allows(allowedFrom, campaign.Status))
            {
                return ServiceResult<CampaignDetailResponse>.Fail(
                    $"Cannot {verb} a campaign in status '{campaign.Status}'.", StatusCodes.Status409Conflict);
            }

            campaign.Status = toStatus;
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, auditAction, EntityName, campaignId.ToString(), cancellationToken);

            CampaignDetailResponse detail = (await BuildDetailAsync(campaignId, cancellationToken))!;
            return ServiceResult<CampaignDetailResponse>.Ok(detail, $"Campaign status is now '{toStatus}'.");
        }

        /// <summary>The validated follow-up settings for a campaign being saved.</summary>
        /// <summary>
        /// Lawful basis and message class from a request: a missing value keeps the current one, an unknown value is refused,
        /// and the pair must satisfy the rule that marketing needs consent.
        /// </summary>
        private static (string? Error, string Basis, string Class) ResolveBasis(
            string? requestedBasis, string? requestedClass, string currentBasis, string currentClass)
        {
            string basis = currentBasis;
            if (!string.IsNullOrWhiteSpace(requestedBasis))
            {
                string? normal = CampaignBasis.NormaliseBasis(requestedBasis);
                if (normal is null)
                {
                    return ($"Lawful basis must be one of: {string.Join(", ", CampaignBasis.Bases)}.", basis, currentClass);
                }

                basis = normal;
            }

            string messageClass = currentClass;
            if (!string.IsNullOrWhiteSpace(requestedClass))
            {
                string? normal = CampaignBasis.NormaliseClass(requestedClass);
                if (normal is null)
                {
                    return ($"Message class must be one of: {string.Join(", ", CampaignBasis.Classes)}.", basis, messageClass);
                }

                messageClass = normal;
            }

            return (CampaignBasis.Validate(basis, messageClass), basis, messageClass);
        }

        private static string? ClipPurpose(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value.Trim();
            return trimmed.Length > 300 ? trimmed[..300] : trimmed;
        }

        private sealed record SeriesPlan(int? SourceCampaignId, int? RootCampaignId, string AudienceMode, bool IncludeNewCandidates);

        /// <summary>
        /// Validates the follow-up options and resolves which series the campaign
        /// joins. Picking any campaign of a series is equivalent — the root is
        /// inherited from the chosen campaign, and the audience is later resolved
        /// across every campaign sharing that root.
        /// </summary>
        /// <param name="campaignId">The campaign being updated, or null when creating.</param>
        private async Task<(string? Error, SeriesPlan Plan)> ResolveSeriesAsync(
            ICampaignSeriesRequest request, int? campaignId, CancellationToken cancellationToken)
        {
            int? sourceId = request.SourceCampaignId;

            // Following up almost always means chasing the people who never answered,
            // so that is what an unspecified mode means once a source is picked.
            string? mode = string.IsNullOrWhiteSpace(request.AudienceMode)
                ? (sourceId is null ? CampaignAudience.All : CampaignAudience.NonResponders)
                : CampaignAudience.Normalize(request.AudienceMode);

            if (mode is null)
            {
                return ($"Audience must be one of: {string.Join(", ", CampaignAudience.Modes)}.",
                    new SeriesPlan(null, null, CampaignAudience.All, false));
            }

            if (sourceId is null)
            {
                if (CampaignAudience.IsSeriesFilter(mode))
                {
                    return ("Choose the campaign to follow up before selecting who to target.",
                        new SeriesPlan(null, null, CampaignAudience.All, false));
                }

                // Standalone: heads its own series, and targets its states in full.
                return (null, new SeriesPlan(null, campaignId, CampaignAudience.All, false));
            }

            if (campaignId is int self && sourceId == self)
            {
                return ("A campaign cannot follow up itself.", new SeriesPlan(null, null, CampaignAudience.All, false));
            }

            var source = await _db.Campaigns.AsNoTracking()
                .Where(c => c.CampaignId == sourceId)
                .Select(c => new { c.CampaignId, c.RootCampaignId, c.SourceCampaignId })
                .FirstOrDefaultAsync(cancellationToken);

            if (source is null)
            {
                return ("The campaign selected to follow up does not exist.",
                    new SeriesPlan(null, null, CampaignAudience.All, false));
            }

            // Walk the source's ancestry: reaching this campaign would close a loop,
            // and a series that references itself can never be resolved.
            if (campaignId is int current)
            {
                int? ancestor = source.SourceCampaignId;
                for (int depth = 0; ancestor is not null && depth < MaxSeriesDepth; depth++)
                {
                    if (ancestor == current)
                    {
                        return ("That campaign already follows up this one, so linking them would form a loop.",
                            new SeriesPlan(null, null, CampaignAudience.All, false));
                    }

                    int lookup = ancestor.Value;
                    ancestor = await _db.Campaigns.AsNoTracking()
                        .Where(c => c.CampaignId == lookup)
                        .Select(c => c.SourceCampaignId)
                        .FirstOrDefaultAsync(cancellationToken);
                }
            }

            // Campaigns created before follow-ups existed have no root of their own.
            int rootId = source.RootCampaignId ?? source.CampaignId;

            return (null, new SeriesPlan(
                source.CampaignId,
                rootId,
                mode,
                CampaignAudience.IsSeriesFilter(mode) && request.IncludeNewCandidates));
        }

        /// <summary>
        /// An SMS campaign needs people to send to (states or languages) and, for every language those people can get, an
        /// approved template. By language, that is each target language; by state, each language of the chosen states.
        /// Empty on other channels.
        /// </summary>
        private async Task<(string? Error, List<CampaignSmsTemplate> Templates)> ResolveSmsTemplatesAsync(
            string channel, List<CampaignSmsTemplateChoice>? choices, int? templateId, List<int> stateIds, List<string> languageCodes,
            Campaign? existing, CancellationToken cancellationToken)
        {
            var none = new List<CampaignSmsTemplate>();
            if (!string.Equals(channel, CampaignChannel.Sms, StringComparison.OrdinalIgnoreCase))
            {
                return (null, none);
            }

            // A campaign from before templates were kept per language can still be edited without them; it cannot be sent.
            choices ??= new List<CampaignSmsTemplateChoice>();
            if (choices.Count == 0 && existing is not null && templateId == existing.SmsTemplateId
                && string.Equals(existing.Channel, CampaignChannel.Sms, StringComparison.OrdinalIgnoreCase)
                && !await _db.CampaignSmsTemplates.AnyAsync(t => t.CampaignId == existing.CampaignId, cancellationToken))
            {
                return (null, none);
            }

            if (stateIds.Count == 0 && languageCodes.Count == 0)
            {
                return ("Choose at least one state, or choose people by language, for this SMS campaign.", none);
            }

            List<string> needed = languageCodes;
            if (needed.Count == 0)
            {
                List<string?> ofStates = await _db.States.AsNoTracking().Where(s => stateIds.Contains(s.StateId))
                    .Select(s => s.LanguageCode).ToListAsync(cancellationToken);
                needed = ofStates.Select(code => string.IsNullOrWhiteSpace(code) ? "en" : code.Trim().ToLowerInvariant()).Distinct().ToList();
            }

            List<int> ids = choices.Select(c => c.TemplateId).Distinct().ToList();
            List<SmsTemplateLanguage> texts = await _db.SmsTemplateLanguages.AsNoTracking()
                .Where(l => ids.Contains(l.TemplateId) && l.IsActive).ToListAsync(cancellationToken);
            var templates = new List<CampaignSmsTemplate>(needed.Count);
            foreach (string language in needed.OrderBy(code => code, StringComparer.Ordinal))
            {
                List<int> chosen = choices.Where(c => string.Equals(c.Language?.Trim(), language, StringComparison.OrdinalIgnoreCase))
                    .Select(c => c.TemplateId).Distinct().ToList();
                if (chosen.Count != 1)
                {
                    return ($"Choose one SMS template for language '{language}'.", none);
                }

                SmsTemplateLanguage? text = texts.FirstOrDefault(l => l.TemplateId == chosen[0]
                    && string.Equals(l.Language.Trim(), language, StringComparison.OrdinalIgnoreCase));
                if (text is null)
                {
                    return ($"The SMS template chosen for language '{language}' has no active text in it.", none);
                }

                if (string.IsNullOrWhiteSpace(text.DltTemplateId))
                {
                    return ($"The SMS template chosen for language '{language}' has no DLT template ID. Choose one from Tata Tele's list.", none);
                }

                if (TataBulkSmsProvider.TextProblem(text.TemplateContent, language) is { } problem)
                {
                    return ($"The SMS template chosen for language '{language}' cannot be used: {problem}.", none);
                }

                templates.Add(new CampaignSmsTemplate { Language = language, TemplateId = text.TemplateId });
            }

            return (null, templates);
        }

        private Task<CampaignDetailResponse?> BuildDetailAsync(int campaignId, CancellationToken cancellationToken) =>
            _db.Campaigns.AsNoTracking()
                .Where(c => c.CampaignId == campaignId)
                .Select(c => new CampaignDetailResponse
                {
                    CampaignId = c.CampaignId,
                    CampaignName = c.CampaignName,
                    Channel = c.Channel,
                    Status = c.Status,
                    CreatedBy = c.CreatedBy,
                    CreatedByName = c.CreatedByNavigation != null ? c.CreatedByNavigation.UserName : null,
                    FormId = c.FormId,
                    FormName = c.Form != null ? c.Form.FormName : null,
                    SmsTemplateId = c.SmsTemplateId,
                    SmsTemplateName = c.SmsTemplate != null ? c.SmsTemplate.TemplateName : null,
                    StateIds = c.CampaignStates.Select(cs => cs.StateId).ToList(),
                    SmsTemplates = c.CampaignSmsTemplates.OrderBy(t => t.Language)
                        .Select(t => new CampaignSmsTemplateChoice { Language = t.Language, TemplateId = t.TemplateId }).ToList(),
                    LanguageCodes = c.CampaignLanguages.Select(cl => cl.LanguageCode).OrderBy(code => code).ToList(),
                    DialerCampaignName = c.DialerCampaignName,
                    SourceCampaignId = c.SourceCampaignId,
                    SourceCampaignName = c.SourceCampaign != null ? c.SourceCampaign.CampaignName : null,
                    RootCampaignId = c.RootCampaignId,
                    AudienceMode = c.AudienceMode ?? CampaignAudience.All,
                    LawfulBasis = c.LawfulBasis,
                    MessageClass = c.MessageClass,
                    Purpose = c.Purpose,
                    IncludeNewCandidates = c.IncludeNewCandidates,
                    // The follow-up rule is frozen once candidates have been pushed:
                    // changing it afterwards would contradict this campaign's own
                    // recipient list, and the series funnel built on it.
                    CanEditAudience = !c.CampaignRecipients.Any(),
                    CreatedDate = c.CreatedDate,
                    RecipientCount = c.CampaignRecipients.Count,
                    SmsCount = c.Smslogs.Count,
                    WhatsAppCount = c.WhatsAppLogs.Count,
                    IvrsCount = c.Ivrslogs.Count,
                    FormResponseCount = c.FormResponses.Count(f => f.Disposition == ResponseDisposition.Completed),
                    DeliveredCount =
                        c.Smslogs.Count(s => s.DeliveryStatus == "Delivered")
                        + c.WhatsAppLogs.Count(w => w.DeliveryStatus == "Delivered" || w.DeliveryStatus == "Read"),
                })
                .FirstOrDefaultAsync(cancellationToken);

        /// <summary>Campaign history, newest first, from the audit trail (no navigation on AuditLog).</summary>
        private IQueryable<CampaignHistoryEntry> HistoryQuery(int campaignId)
        {
            string entityId = campaignId.ToString();
            return _db.AuditLogs.AsNoTracking()
                .Where(a => a.EntityName == EntityName && a.EntityId == entityId)
                .OrderByDescending(a => a.CreatedDate)
                .Select(a => new CampaignHistoryEntry
                {
                    AuditId = a.AuditId,
                    UserId = a.UserId,
                    UserName = _db.Users.Where(u => u.UserId == a.UserId).Select(u => u.UserName).FirstOrDefault(),
                    Action = a.Action,
                    CreatedDate = a.CreatedDate,
                });
        }

        private static IQueryable<Campaign> ApplyCampaignSort(IQueryable<Campaign> query, CampaignQueryParameters p)
        {
            bool desc = p.SortDescending;
            return (p.SortBy?.Trim().ToLowerInvariant()) switch
            {
                "name" or "campaignname" => desc ? query.OrderByDescending(c => c.CampaignName) : query.OrderBy(c => c.CampaignName),
                "status" => desc ? query.OrderByDescending(c => c.Status) : query.OrderBy(c => c.Status),
                "channel" => desc ? query.OrderByDescending(c => c.Channel) : query.OrderBy(c => c.Channel),
                "recipients" => desc
                    ? query.OrderByDescending(c => c.CampaignRecipients.Count)
                    : query.OrderBy(c => c.CampaignRecipients.Count),
                "campaignid" => desc ? query.OrderByDescending(c => c.CampaignId) : query.OrderBy(c => c.CampaignId),
                _ => desc ? query.OrderByDescending(c => c.CreatedDate) : query.OrderBy(c => c.CreatedDate),
            };
        }

        private static IQueryable<CampaignRecipient> ApplyRecipientSort(IQueryable<CampaignRecipient> query, CampaignRecipientQueryParameters p)
        {
            bool desc = p.SortDescending;
            return (p.SortBy?.Trim().ToLowerInvariant()) switch
            {
                "reference" or "referenceid" => desc ? query.OrderByDescending(r => r.ReferenceId) : query.OrderBy(r => r.ReferenceId),
                "status" or "deliverystatus" => desc ? query.OrderByDescending(r => r.DeliveryStatus) : query.OrderBy(r => r.DeliveryStatus),
                _ => desc ? query.OrderByDescending(r => r.CampaignRecipientId) : query.OrderBy(r => r.CampaignRecipientId),
            };
        }

        /// <summary>Filters requested state ids to those that actually exist.</summary>
        private async Task<List<int>> ValidStateIdsAsync(List<int>? stateIds, CancellationToken cancellationToken)
        {
            if (stateIds is null || stateIds.Count == 0)
            {
                return new List<int>();
            }

            List<int> distinct = stateIds.Distinct().ToList();
            return await _db.States
                .Where(s => distinct.Contains(s.StateId))
                .Select(s => s.StateId)
                .ToListAsync(cancellationToken);
        }

        /// <summary>Requested language codes, lower case, kept only when the Languages table has them.</summary>
        private async Task<List<string>> ValidLanguageCodesAsync(List<string>? codes, CancellationToken cancellationToken)
        {
            List<string> wanted = (codes ?? new List<string>())
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => c.Trim().ToLowerInvariant())
                .Distinct()
                .ToList();
            if (wanted.Count == 0)
            {
                return wanted;
            }

            List<string?> known = await _db.Languages.AsNoTracking()
                .Where(l => l.LanguageCode != null && wanted.Contains(l.LanguageCode))
                .Select(l => l.LanguageCode)
                .ToListAsync(cancellationToken);
            var knownSet = known.Where(k => k is not null).Select(k => k!.Trim().ToLowerInvariant()).ToHashSet();
            return wanted.Where(knownSet.Contains).ToList();
        }

        private static double Percent(long part, long total) =>
            total == 0 ? 0 : Math.Round((double)part / total * 100, 1);
    }
}
