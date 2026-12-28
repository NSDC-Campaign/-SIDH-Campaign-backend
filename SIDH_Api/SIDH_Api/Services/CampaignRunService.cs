using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Background sending of a campaign (SMS). Start checks the campaign as Execute does, works out the audience with
    /// the same rules as the review screen (target states, already-sent and earlier non-responders held back unless
    /// ticked, opt-outs and wrong numbers left out) and records a run. The worker then sends it in batches:
    /// <list type="bullet">
    /// <item>in reference ID order, saving the last one after each batch, so a restart carries on from there;</item>
    /// <item>never to anyone this run already has an SMS log for, so nothing is sent twice after a crash;</item>
    /// <item>at most CampaignRuns:MaxPerSecond messages a second, a few at a time;</item>
    /// <item>stopping by itself (Halted) when the gateway says every following message would fail too.</item>
    /// </list>
    /// Pause and Stop take effect at the end of the current batch.
    /// </summary>
    public sealed class CampaignRunService : ICampaignRunService
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly SidhContext _db;
        private readonly ICampaignAudienceService _audience;
        private readonly ISidhCandidateService _sidh;
        private readonly ISmsCampaignSender _sender;
        private readonly IServiceScopeFactory _scopes;
        private readonly IAuditService _audit;
        private readonly ICampaignSkipService _skips;
        private readonly ICampaignSmsFileService _files;
        private readonly CampaignRulesSettings _rules;
        private readonly CampaignRunSettings _settings;
        private readonly ILogger<CampaignRunService> _logger;

        public CampaignRunService(
            SidhContext db,
            ICampaignAudienceService audience,
            ISidhCandidateService sidh,
            ISmsCampaignSender sender,
            IServiceScopeFactory scopes,
            IAuditService audit,
            ICampaignSkipService skips,
            ICampaignSmsFileService files,
            IOptions<CampaignRulesSettings> rules,
            IOptions<CampaignRunSettings> settings,
            ILogger<CampaignRunService> logger)
        {
            _skips = skips;
            _files = files;
            _db = db;
            _audience = audience;
            _sidh = sidh;
            _sender = sender;
            _scopes = scopes;
            _audit = audit;
            _rules = rules.Value;
            _settings = settings.Value;
            _logger = logger;
        }

        // ------------------------------------------------------------------ operator actions

        public async Task<ServiceResult<CampaignRunResponse>> StartAsync(
            int campaignId, ExecuteCampaignRequest request, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignRunResponse>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            if (!CampaignStatus.CanSend(campaign.Status))
            {
                return ServiceResult<CampaignRunResponse>.Fail(CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            if (CampaignBasis.RunBlockedReason(campaign.LawfulBasis, campaign.MessageClass, _rules.RequireLawfulBasis) is { } blocked)
            {
                return ServiceResult<CampaignRunResponse>.Fail(blocked, StatusCodes.Status409Conflict);
            }

            if (!string.Equals(campaign.Channel, CampaignChannel.Sms, StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<CampaignRunResponse>.Fail(
                    "Background sending is available for SMS campaigns only.", StatusCodes.Status400BadRequest);
            }

            if (campaign.SmsTemplateId is null)
            {
                return ServiceResult<CampaignRunResponse>.Fail(
                    "This SMS campaign has no template. Select an SMS template on the campaign first.", StatusCodes.Status400BadRequest);
            }

            SmsFilePlanResult files = await _files.PlanAsync(campaign, cancellationToken);
            if (files.Problem is not null)
            {
                return ServiceResult<CampaignRunResponse>.Fail(files.Problem, StatusCodes.Status400BadRequest);
            }

            if (!files.ByFile && await _sender.PlanAsync(campaign, cancellationToken) is null)
            {
                return ServiceResult<CampaignRunResponse>.Fail(
                    "One of the campaign's SMS templates has no active text, so nothing can be sent.", StatusCodes.Status400BadRequest);
            }

            request.ReferenceIds = Clean(request.ReferenceIds);
            if (!request.SelectAll && request.ReferenceIds.Count == 0)
            {
                return ServiceResult<CampaignRunResponse>.Fail(
                    "Nobody is selected. Tick candidates, or choose Select all.", StatusCodes.Status400BadRequest);
            }

            if (request.SelectAll)
            {
                request.ReferenceIds = new List<string>();
            }

            request.Summary = false;

            if (await _db.CampaignRuns.AsNoTracking().AnyAsync(
                    r => r.CampaignId == campaignId && CampaignRunStatus.Active.Contains(r.Status), cancellationToken))
            {
                return ServiceResult<CampaignRunResponse>.Fail(
                    "This campaign is already being sent. Resume or stop that send first.", StatusCodes.Status409Conflict);
            }

            // An earlier send (stopped meanwhile) may have a file nobody knows the outcome of: its people must not be sent
            // to again before that is cleared up.
            if (await _files.BlockedByFileAsync(campaignId, cancellationToken) is { } openFile)
            {
                return ServiceResult<CampaignRunResponse>.Fail(openFile, StatusCodes.Status409Conflict);
            }

            ResolvedAudience audience;
            try
            {
                audience = await _audience.ResolveAsync(campaign, request, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not resolve the audience to start a run of campaign {CampaignId}.", campaignId);
                return ServiceResult<CampaignRunResponse>.Fail("Could not read the candidate list.", StatusCodes.Status502BadGateway);
            }

            if (audience.Targets.Count == 0)
            {
                await _skips.RecordAsync(campaignId, campaign.Channel, audience.SkippedEntries(), cancellationToken);
                return ServiceResult<CampaignRunResponse>.Fail(audience.EmptyReason("send", "sent"), StatusCodes.Status400BadRequest);
            }

            long startLogId = await _db.Smslogs.AsNoTracking().MaxAsync(l => (long?)l.SmslogId, cancellationToken) ?? 0;
            DateTime now = DateTime.UtcNow;
            var run = new CampaignRun
            {
                CampaignId = campaignId,
                Channel = campaign.Channel,
                Status = CampaignRunStatus.Running,
                Total = audience.Targets.Count,
                ExcludedAlreadySent = audience.ExcludedAlreadySent,
                ExcludedPending = audience.ExcludedPending,
                ExcludedOptedOut = audience.OptedOut,
                ExcludedWrongNumber = audience.ExcludedWrongNumber,
                ExcludedResponded = audience.RespondedHere,
                StartLogId = startLogId,
                RequestJson = JsonSerializer.Serialize(request, Json),
                StartedBy = userId,
                CreatedDate = now,
                UpdatedDate = now,
            };

            _db.CampaignRuns.Add(run);
            campaign.Status = CampaignStatus.Running;
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // Two starts at the same moment: the unique index lets one through.
                _logger.LogWarning(ex, "A second run of campaign {CampaignId} was refused.", campaignId);
                return ServiceResult<CampaignRunResponse>.Fail(
                    "This campaign is already being sent. Resume or stop that send first.", StatusCodes.Status409Conflict);
            }

            await _audit.LogAsync(userId, "StartCampaignRun", nameof(CampaignRun), run.CampaignRunId.ToString(), cancellationToken);
            _logger.LogInformation("Campaign {CampaignId}: run {RunId} started for {Total} candidate(s).", campaignId, run.CampaignRunId, run.Total);

            return ServiceResult<CampaignRunResponse>.Ok(await RespondAsync(run, cancellationToken),
                $"Sending started for {run.Total:N0} candidate(s). It carries on in the background; you can close this page.");
        }

        public async Task<ServiceResult<CampaignSmsCountResponse>> CountAsync(
            int campaignId, ExecuteCampaignRequest request, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignSmsCountResponse>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            SmsFilePlanResult files = await _files.PlanAsync(campaign, cancellationToken);
            if (files.Plan is not { } plan)
            {
                return ServiceResult<CampaignSmsCountResponse>.Fail(
                    files.Problem ?? "The active SMS gateway does not send files.", StatusCodes.Status400BadRequest);
            }

            request.ReferenceIds = request.SelectAll ? new List<string>() : Clean(request.ReferenceIds);
            if (!request.SelectAll && request.ReferenceIds.Count == 0)
            {
                return ServiceResult<CampaignSmsCountResponse>.Fail(
                    "Nobody is selected. Tick candidates, or choose Select all.", StatusCodes.Status400BadRequest);
            }

            ResolvedAudience audience;
            try
            {
                audience = await _audience.ResolveAsync(campaign, request, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not resolve the audience to count campaign {CampaignId}.", campaignId);
                return ServiceResult<CampaignSmsCountResponse>.Fail("Could not read the candidate list.", StatusCodes.Status502BadGateway);
            }

            return ServiceResult<CampaignSmsCountResponse>.Ok(await _files.CountAsync(plan, audience.Targets, cancellationToken));
        }

        public async Task<ServiceResult<CampaignRunResponse?>> GetCurrentAsync(int campaignId, CancellationToken cancellationToken = default)
        {
            CampaignRun? run = await _db.CampaignRuns.AsNoTracking()
                .Where(r => r.CampaignId == campaignId)
                .OrderByDescending(r => r.CampaignRunId)
                .FirstOrDefaultAsync(cancellationToken);
            return ServiceResult<CampaignRunResponse?>.Ok(run is null ? null : await RespondAsync(run, cancellationToken));
        }

        private async Task<CampaignRunResponse> RespondAsync(CampaignRun run, CancellationToken cancellationToken) =>
            ToResponse(run, await _files.GetProgressAsync(run.CampaignRunId, cancellationToken));

        public Task<ServiceResult<CampaignRunResponse>> PauseAsync(int campaignId, int runId, int userId, CancellationToken cancellationToken = default) =>
            ChangeAsync(campaignId, runId, userId, "PauseCampaignRun", CampaignRunStatus.CanPause, run =>
            {
                run.Status = CampaignRunStatus.Paused;
                return "Paused. A file already being uploaded still goes out; Resume carries on with those not yet sent.";
            }, cancellationToken);

        public Task<ServiceResult<CampaignRunResponse>> ResumeAsync(int campaignId, int runId, int userId, CancellationToken cancellationToken = default) =>
            ChangeAsync(campaignId, runId, userId, "ResumeCampaignRun", CampaignRunStatus.CanResume, run =>
            {
                run.Status = CampaignRunStatus.Running;
                run.StoppedReason = null;
                run.LastError = null;
                run.LeaseOwner = null;
                run.LeaseUntil = null;
                return "Resumed. Sending carries on with those not yet sent.";
            }, cancellationToken);

        public Task<ServiceResult<CampaignRunResponse>> StopAsync(int campaignId, int runId, int userId, CancellationToken cancellationToken = default) =>
            ChangeAsync(campaignId, runId, userId, "StopCampaignRun", CampaignRunStatus.CanStop, run =>
            {
                run.Status = CampaignRunStatus.Stopped;
                run.StoppedReason = "Stopped by an operator.";
                run.FinishedDate = DateTime.UtcNow;
                return "Stopped. Those already sent are held back if you send this campaign again.";
            }, cancellationToken);

        private async Task<ServiceResult<CampaignRunResponse>> ChangeAsync(
            int campaignId, int runId, int userId, string auditAction, Func<string?, bool> allowed,
            Func<CampaignRun, string> apply, CancellationToken cancellationToken)
        {
            CampaignRun? run = await _db.CampaignRuns
                .FirstOrDefaultAsync(r => r.CampaignRunId == runId && r.CampaignId == campaignId, cancellationToken);
            if (run is null)
            {
                return ServiceResult<CampaignRunResponse>.Fail("That send was not found.", StatusCodes.Status404NotFound);
            }

            if (!allowed(run.Status))
            {
                return ServiceResult<CampaignRunResponse>.Fail($"This send is {run.Status}, so that is not possible now.", StatusCodes.Status409Conflict);
            }

            if (auditAction == "ResumeCampaignRun")
            {
                Campaign? campaign = await _db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
                if (campaign is null || !CampaignStatus.CanSend(campaign.Status))
                {
                    return ServiceResult<CampaignRunResponse>.Fail(CampaignStatus.SendBlockedMessage(campaign?.Status), StatusCodes.Status409Conflict);
                }

                if (await _files.BlockedByFileAsync(campaignId, cancellationToken) is { } openFile)
                {
                    return ServiceResult<CampaignRunResponse>.Fail(openFile, StatusCodes.Status409Conflict);
                }
            }

            string message = apply(run);
            run.UpdatedDate = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, auditAction, nameof(CampaignRun), runId.ToString(), cancellationToken);
            return ServiceResult<CampaignRunResponse>.Ok(await RespondAsync(run, cancellationToken), message);
        }

        // ------------------------------------------------------------------ worker

        public async Task<int?> ClaimNextAsync(string owner, IReadOnlyCollection<int> skip, CancellationToken cancellationToken = default)
        {
            DateTime now = DateTime.UtcNow;
            List<int> ids = await _db.CampaignRuns.AsNoTracking()
                .Where(r => r.Status == CampaignRunStatus.Running && (r.LeaseUntil == null || r.LeaseUntil < now))
                .OrderBy(r => r.CampaignRunId)
                .Select(r => r.CampaignRunId)
                .Take(10)
                .ToListAsync(cancellationToken);

            foreach (int id in ids.Where(i => !skip.Contains(i)))
            {
                // Only one server wins: the update matches only while nobody holds the run.
                DateTime until = now + _settings.Lease;
                int taken = await _db.CampaignRuns
                    .Where(r => r.CampaignRunId == id && r.Status == CampaignRunStatus.Running && (r.LeaseUntil == null || r.LeaseUntil < now))
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseOwner, owner).SetProperty(r => r.LeaseUntil, until), cancellationToken);
                if (taken == 1)
                {
                    return id;
                }
            }

            return null;
        }

        public async Task ProcessAsync(int runId, string owner, CancellationToken stoppingToken)
        {
            try
            {
                await SendRunAsync(runId, owner, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await ReleaseAsync(runId, owner, null);
            }
            catch (CandidatesLoadingException ex)
            {
                // Just after a restart: the candidate list is still being read. Not an error; tried again in a minute.
                _logger.LogInformation("Run {RunId} waits for the candidate list to load.", runId);
                string note = ex.ReadFailed
                    ? "Trying again in a minute: the candidate list could not be read from the database."
                    : "Waiting for the candidate list to load after a restart; trying again in a minute.";
                DateTime retryAt = DateTime.UtcNow.AddMinutes(1);
                await _db.CampaignRuns
                    .Where(r => r.CampaignRunId == runId && r.LeaseOwner == owner)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastError, note)
                        .SetProperty(r => r.LeaseUntil, retryAt)
                        .SetProperty(r => r.UpdatedDate, DateTime.UtcNow), CancellationToken.None);
            }
            catch (Exception ex)
            {
                // Recorded on the run for the page, and tried again a minute later (the lease is kept until then).
                _logger.LogError(ex, "Run {RunId} met an error; it is tried again in a minute.", runId);
                string error = Truncate($"Trying again in a minute after an error: {ex.Message}", 1000);
                DateTime retryAt = DateTime.UtcNow.AddMinutes(1);
                await _db.CampaignRuns
                    .Where(r => r.CampaignRunId == runId && r.LeaseOwner == owner)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.LastError, error)
                        .SetProperty(r => r.LeaseUntil, retryAt)
                        .SetProperty(r => r.UpdatedDate, DateTime.UtcNow), CancellationToken.None);
            }
        }

        private async Task SendRunAsync(int runId, string owner, CancellationToken stoppingToken)
        {
            CampaignRun? run = await _db.CampaignRuns.AsNoTracking().FirstOrDefaultAsync(r => r.CampaignRunId == runId, stoppingToken);
            if (run is null || run.Status != CampaignRunStatus.Running)
            {
                await ReleaseAsync(runId, owner, null);
                return;
            }

            Campaign? campaign = await _db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.CampaignId == run.CampaignId, stoppingToken);
            if (campaign is null || !CampaignStatus.CanSend(campaign.Status))
            {
                await HaltAsync(runId, owner, CampaignStatus.SendBlockedMessage(campaign?.Status));
                return;
            }

            ExecuteCampaignRequest request = JsonSerializer.Deserialize<ExecuteCampaignRequest>(run.RequestJson, Json) ?? new ExecuteCampaignRequest();

            // A file left over from a worker that stopped: a half-built one is dropped, an uploaded one without an answer
            // holds the run until an operator has checked it.
            if (await _files.RecoverAsync(runId, stoppingToken) is { } openFile)
            {
                await HaltAsync(runId, owner, openFile);
                return;
            }

            SmsFilePlanResult files = await _files.PlanAsync(campaign, stoppingToken);
            if (files.Problem is not null)
            {
                await HaltAsync(runId, owner, files.Problem);
                return;
            }

            if (files.Plan is not null)
            {
                await SendFilesAsync(run, campaign, files.Plan, request, owner, stoppingToken);
                return;
            }

            SmsSendPlan? plan = await _sender.PlanAsync(campaign, stoppingToken);
            if (plan is null)
            {
                await HaltAsync(runId, owner, "One of the campaign's SMS templates has no active text.");
                return;
            }

            // Only reference IDs are kept for the hours a send can take; each batch is looked up in the list held at
            // the time (see the loop).
            List<string> queue = await PrepareQueueAsync(run, campaign, request, stoppingToken);

            var pacer = new SendPacer(_settings.MaxPerSecond);
            int batchSize = _settings.EffectiveBatchSize;
            for (int start = 0; start < queue.Count; start += batchSize)
            {
                // Pause, Stop, or a campaign stopped on its own page: noticed between batches.
                string? status = await _db.CampaignRuns.AsNoTracking()
                    .Where(r => r.CampaignRunId == runId).Select(r => r.Status).FirstOrDefaultAsync(stoppingToken);
                if (status != CampaignRunStatus.Running)
                {
                    _logger.LogInformation("Run {RunId} is {Status}; the worker lets it go.", runId, status);
                    await ReleaseAsync(runId, owner, null);
                    return;
                }

                string? campaignStatus = await _db.Campaigns.AsNoTracking()
                    .Where(c => c.CampaignId == run.CampaignId).Select(c => c.Status).FirstOrDefaultAsync(stoppingToken);
                if (!CampaignStatus.CanSend(campaignStatus))
                {
                    await HaltAsync(runId, owner, CampaignStatus.SendBlockedMessage(campaignStatus));
                    return;
                }

                // The batch's candidates from the list held now (newer data after a sync). Anyone no longer in it is
                // counted as not sent.
                List<string> ids = queue.GetRange(start, Math.Min(batchSize, queue.Count - start));
                IReadOnlyDictionary<string, SidhCandidate> current = await _sidh.FindAsync(ids, stoppingToken);
                List<SidhCandidate> batch = ids.Select(id => current.GetValueOrDefault(id)).OfType<SidhCandidate>().ToList();
                int gone = ids.Count - batch.Count;
                var goneSkips = ids.Where(id => !current.ContainsKey(id))
                    .Select(id => new SkipEntry(id, SkipReason.NotSent, "No longer in the candidate list.")).ToList();

                BatchResult result = batch.Count == 0
                    ? new BatchResult(0, 0, 0, null, Complete: true, Array.Empty<SkipEntry>())
                    : await SendBatchAsync(plan, batch, request.ProviderId, run.StartedBy, pacer, stoppingToken);
                result = result with { NotSent = result.NotSent + gone };
                await _skips.RecordAsync(run.CampaignId, campaign.Channel, result.Skipped.Concat(goneSkips).ToList(), CancellationToken.None);

                // The cursor moves only past a batch sent in full; a batch cut short is picked up again (the SMS logs
                // keep its sent part from going twice).
                string? last = result.Complete ? ids[^1] : null;

                DateTime now = DateTime.UtcNow;
                DateTime until = now + _settings.Lease;
                await _db.CampaignRuns.Where(r => r.CampaignRunId == runId)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.Sent, r => r.Sent + result.Sent)
                        .SetProperty(r => r.Failed, r => r.Failed + result.Failed)
                        .SetProperty(r => r.NotSent, r => r.NotSent + result.NotSent)
                        .SetProperty(r => r.LastReferenceId, r => last ?? r.LastReferenceId)
                        .SetProperty(r => r.LastError, (string?)null)
                        .SetProperty(r => r.UpdatedDate, now)
                        .SetProperty(r => r.LeaseUntil, until), CancellationToken.None);

                if (result.HaltReason is not null)
                {
                    _logger.LogError("Run {RunId} (campaign {CampaignId}) halted: {Reason}", runId, run.CampaignId, result.HaltReason);
                    await HaltAsync(runId, owner, result.HaltReason);
                    return;
                }

                if (stoppingToken.IsCancellationRequested)
                {
                    await ReleaseAsync(runId, owner, null);
                    return;
                }
            }

            await CompleteAsync(runId, run.CampaignId);
        }

        /// <summary>Sends the run as Excel files (see CampaignSmsFileService).</summary>
        private async Task SendFilesAsync(
            CampaignRun run, Campaign campaign, SmsFilePlan plan, ExecuteCampaignRequest request, string owner, CancellationToken stoppingToken)
        {
            int runId = run.CampaignRunId;
            List<string> queue = await PrepareQueueAsync(run, campaign, request, stoppingToken);
            (SmsFileRunEnd end, string? reason) = await _files.SendAsync(run, campaign, plan, request, queue, owner, stoppingToken);
            switch (end)
            {
                case SmsFileRunEnd.Done:
                    await CompleteAsync(runId, run.CampaignId);
                    break;

                case SmsFileRunEnd.Halted:
                    _logger.LogError("Run {RunId} (campaign {CampaignId}) halted: {Reason}", runId, run.CampaignId, reason);
                    await HaltAsync(runId, owner, reason ?? "The SMS gateway refused to send.");
                    break;

                default:
                    // Let go because the campaign itself was stopped on its page: the run says so. Otherwise it was
                    // paused or stopped here, or the server is shutting down and another worker takes it up.
                    string? campaignStatus = await _db.Campaigns.AsNoTracking()
                        .Where(c => c.CampaignId == run.CampaignId).Select(c => c.Status).FirstOrDefaultAsync(CancellationToken.None);
                    if (!CampaignStatus.CanSend(campaignStatus))
                    {
                        await HaltAsync(runId, owner, CampaignStatus.SendBlockedMessage(campaignStatus));
                    }
                    else
                    {
                        await ReleaseAsync(runId, owner, null);
                    }

                    break;
            }
        }

        private async Task CompleteAsync(int runId, int campaignId)
        {
            DateTime finished = DateTime.UtcNow;
            await _db.CampaignRuns
                .Where(r => r.CampaignRunId == runId && r.Status == CampaignRunStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, CampaignRunStatus.Completed)
                    .SetProperty(r => r.FinishedDate, finished)
                    .SetProperty(r => r.UpdatedDate, finished)
                    .SetProperty(r => r.LeaseOwner, (string?)null)
                    .SetProperty(r => r.LeaseUntil, (DateTime?)null), CancellationToken.None);
            _logger.LogInformation("Run {RunId} (campaign {CampaignId}) completed.", runId, campaignId);
        }

        /// <summary>
        /// Who this run still has to send to, as reference IDs in order. The audience, the logs and the other working
        /// lists live only in this method, so they are freed before the hours of sending begin. On a resume the
        /// progress figures are worked out again here.
        /// </summary>
        private async Task<List<string>> PrepareQueueAsync(
            CampaignRun run, Campaign campaign, ExecuteCampaignRequest request, CancellationToken stoppingToken)
        {
            ResolvedAudience audience = await _audience.ResolveAsync(campaign, request, stoppingToken);
            await _skips.RecordAsync(campaign.CampaignId, campaign.Channel, audience.SkippedEntries(), stoppingToken);

            // Everyone this run already has an SMS log for (sent or failed): never sent to again by this run.
            var logged = await _db.Smslogs.AsNoTracking()
                .Where(l => l.CampaignId == run.CampaignId && l.SmslogId > run.StartLogId)
                .Select(l => new { l.ReferenceId, Sent = l.SentDate != null })
                .ToListAsync(stoppingToken);
            var handled = logged.Select(l => l.ReferenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            List<string> queue = Queue(audience.Targets, handled);

            // A resumed run counts sent and failed again from the logs (a batch cut short by a restart was sent but not
            // counted). Everyone without a log is in the queue again, including those not sent last time (they are
            // checked again and counted afresh) and candidates who joined the audience meanwhile, so "not sent" starts
            // from zero and the total is worked out again.
            if (run.LastReferenceId is not null || logged.Count > 0 || run.NotSent > 0)
            {
                int sent = logged.Count(l => l.Sent);
                int failed = logged.Count - sent;
                int total = sent + failed + queue.Count;
                await _db.CampaignRuns.Where(r => r.CampaignRunId == run.CampaignRunId)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Sent, sent).SetProperty(r => r.Failed, failed)
                        .SetProperty(r => r.NotSent, 0).SetProperty(r => r.Total, total), stoppingToken);
            }

            _logger.LogInformation("Run {RunId} (campaign {CampaignId}): {Count} candidate(s) to send.", run.CampaignRunId, run.CampaignId, queue.Count);

            return queue;
        }

        private sealed record BatchResult(int Sent, int Failed, int NotSent, string? HaltReason, bool Complete, IReadOnlyList<SkipEntry> Skipped);

        /// <summary>
        /// Sends one batch, a few at a time, each message in its own scope (its own database context). A halt stops new
        /// messages from starting; those already started finish and are counted. A message once started is never cut off
        /// part way (it could be sent and not logged), even when the server is shutting down.
        /// </summary>
        private async Task<BatchResult> SendBatchAsync(
            SmsSendPlan plan, List<SidhCandidate> batch, int? providerId, int userId, SendPacer pacer, CancellationToken stoppingToken)
        {
            int sent = 0, failed = 0, notSent = 0, started = 0;
            var skipped = new System.Collections.Concurrent.ConcurrentBag<SkipEntry>();
            string? haltReason = null;
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

            try
            {
                await Parallel.ForEachAsync(batch,
                    new ParallelOptions { MaxDegreeOfParallelism = _settings.EffectiveParallelSends, CancellationToken = cts.Token },
                    async (candidate, token) =>
                    {
                        await pacer.WaitAsync(token);
                        if (token.IsCancellationRequested)
                        {
                            return;
                        }

                        Interlocked.Increment(ref started);
                        await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
                        ISmsCampaignSender sender = scope.ServiceProvider.GetRequiredService<ISmsCampaignSender>();

                        SmsSendOutcome outcome;
                        try
                        {
                            outcome = await sender.SendAsync(plan, candidate, providerId, userId, CancellationToken.None);
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(ex, "Sending to {ReferenceId} failed in campaign {CampaignId}.", candidate.ReferenceId, plan.CampaignId);
                            outcome = new SmsSendOutcome(SmsSendOutcomeKind.NotSent, "Error while sending.");
                        }

                        if (outcome.Kind != SmsSendOutcomeKind.Sent)
                        {
                            skipped.Add(new SkipEntry(candidate.ReferenceId, outcome.Skip ?? SkipReason.NotSent, outcome.Reason, candidate.StateId));
                        }

                        switch (outcome.Kind)
                        {
                            case SmsSendOutcomeKind.Sent:
                                Interlocked.Increment(ref sent);
                                break;
                            case SmsSendOutcomeKind.Failed:
                                Interlocked.Increment(ref failed);
                                break;
                            case SmsSendOutcomeKind.NotSent:
                                Interlocked.Increment(ref notSent);
                                break;
                            case SmsSendOutcomeKind.Halted:
                                Interlocked.Increment(ref failed);
                                Interlocked.CompareExchange(ref haltReason, outcome.Reason ?? "The SMS gateway refused to send.", null);
                                cts.Cancel();
                                break;
                        }
                    });
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                // A halt or a shutdown: the messages already started have finished and are counted above.
            }

            bool complete = haltReason is null && !cts.IsCancellationRequested && started == batch.Count;
            return new BatchResult(sent, failed, notSent, haltReason, complete, skipped.ToList());
        }

        private async Task HaltAsync(int runId, string owner, string reason)
        {
            string text = Truncate(reason, 1000);
            DateTime now = DateTime.UtcNow;
            await _db.CampaignRuns
                .Where(r => r.CampaignRunId == runId && r.Status == CampaignRunStatus.Running)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, CampaignRunStatus.Halted)
                    .SetProperty(r => r.StoppedReason, text)
                    .SetProperty(r => r.UpdatedDate, now), CancellationToken.None);
            await ReleaseAsync(runId, owner, null);
        }

        private Task ReleaseAsync(int runId, string owner, DateTime? until) =>
            _db.CampaignRuns
                .Where(r => r.CampaignRunId == runId && r.LeaseOwner == owner)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseOwner, (string?)null).SetProperty(r => r.LeaseUntil, until), CancellationToken.None);

        // ------------------------------------------------------------------ pure helpers (tested)

        /// <summary>
        /// Who is still to be sent: the audience in reference ID order, without those this run already logged (sent or
        /// failed). Not limited to IDs after the run's last position: a candidate who joined the audience during the run
        /// (a candidate sync) may sort before it and must still be sent to.
        /// </summary>
        public static List<string> Queue(IEnumerable<SidhCandidate> targets, IReadOnlySet<string> handled) =>
            targets
                .Select(c => c.ReferenceId)
                .Where(id => !handled.Contains(id))
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>
        /// About how many files the send takes in all: those not refused, plus the people left over at so many a file.
        /// </summary>
        public static int ExpectedFiles(IReadOnlyCollection<CampaignSmsFile> files, int remaining, int peoplePerFile, int languages = 1)
        {
            List<CampaignSmsFile> kept = files.Where(f => f.Status != SmsFileStatus.Failed).ToList();
            int notBegun = Math.Max(0, languages - kept.Select(f => f.Language).Distinct(StringComparer.OrdinalIgnoreCase).Count());

            // People in a file still being built or waiting for an answer are not counted as sent yet.
            CampaignSmsFile? building = kept.FirstOrDefault(f => f.Status == SmsFileStatus.Preparing && f.UploadStartedDate is null);
            int placed = kept.Where(f => f.Status != SmsFileStatus.Submitted && f != building).Sum(f => f.PeopleCount);
            int left = Math.Max(0, remaining - placed);
            int more = (int)Math.Ceiling(left / (double)Math.Max(1, peoplePerFile));
            // A file has one language, so each language not begun yet needs at least one more.
            int least = (building is null ? 0 : 1) + (left > 0 ? notBegun : 0);
            return kept.Count - (building is null ? 0 : 1) + Math.Max(more, least);
        }

        public static CampaignRunResponse ToResponse(CampaignRun run, SmsFileProgress? progress = null)
        {
            CampaignRunResponse response = Summarise(run);
            if (progress is null || (progress.Files.Count == 0 && progress.PeoplePerFile is null))
            {
                return response;
            }

            response.ByFile = true;
            response.FilesSubmitted = progress.Files.Count(f => f.Status == SmsFileStatus.Submitted);
            response.FilesExpected = CampaignRunStatus.IsActive(run.Status) && progress.PeoplePerFile is int perFile
                ? progress.Planned is int planned
                    ? Math.Max(planned, progress.Files.Count(f => f.Status != SmsFileStatus.Failed))
                    : ExpectedFiles(progress.Files, response.Remaining, perFile, progress.Languages)
                : progress.Files.Count(f => f.Status != SmsFileStatus.Failed);
            response.Files = progress.Files.Select(f => new CampaignSmsFileResponse
            {
                FileId = f.CampaignSmsFileId,
                FileNumber = f.FileNumber,
                Language = progress.LanguageNames?.GetValueOrDefault(f.Language.Trim()) ?? f.Language,
                Status = f.Status == SmsFileStatus.Preparing && f.UploadStartedDate is not null ? "Uploading" : f.Status,
                PeopleCount = f.PeopleCount,
                ProviderCampaignId = f.ProviderCampaignId,
                ErrorMessage = f.ErrorMessage,
                UploadStartedDate = f.UploadStartedDate is DateTime u ? Utc(u) : null,
                SubmittedDate = f.SubmittedDate is DateTime s ? Utc(s) : null,
            }).ToList();
            return response;
        }

        private static CampaignRunResponse Summarise(CampaignRun run)
        {
            int done = run.Sent + run.Failed + run.NotSent;
            int total = Math.Max(run.Total, done);
            return new CampaignRunResponse
            {
                RunId = run.CampaignRunId,
                CampaignId = run.CampaignId,
                Channel = run.Channel,
                Status = run.Status,
                Total = total,
                Sent = run.Sent,
                Failed = run.Failed,
                NotSent = run.NotSent,
                Done = done,
                Remaining = run.Status == CampaignRunStatus.Completed ? 0 : Math.Max(0, total - done),
                Percent = run.Status == CampaignRunStatus.Completed ? 100 : total == 0 ? 0 : (int)Math.Floor(done * 100.0 / total),
                ExcludedAlreadySent = run.ExcludedAlreadySent,
                ExcludedPending = run.ExcludedPending,
                ExcludedOptedOut = run.ExcludedOptedOut,
                ExcludedWrongNumber = run.ExcludedWrongNumber,
                ExcludedResponded = run.ExcludedResponded,
                StoppedReason = run.StoppedReason,
                GatewayBusy = run.Status == CampaignRunStatus.Halted && SmsGatewayBusy.Is(run.StoppedReason),
                LastError = run.LastError,
                CreatedDate = Utc(run.CreatedDate),
                UpdatedDate = Utc(run.UpdatedDate),
                FinishedDate = run.FinishedDate is DateTime f ? Utc(f) : null,
                IsActive = CampaignRunStatus.IsActive(run.Status),
                CanPause = CampaignRunStatus.CanPause(run.Status),
                CanResume = CampaignRunStatus.CanResume(run.Status),
                CanStop = CampaignRunStatus.CanStop(run.Status),
            };
        }

        private static List<string> Clean(List<string>? ids) =>
            (ids ?? new List<string>())
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

        /// <summary>Stored as UTC; marked so, so the browser shows it in local time.</summary>
        private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

        private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];
    }

    /// <summary>Spaces message starts evenly: at most <c>perSecond</c> a second across all parallel sends (0 = no limit).</summary>
    public sealed class SendPacer
    {
        private readonly TimeSpan _interval;
        private readonly object _gate = new();
        private DateTime _next = DateTime.MinValue;

        public SendPacer(double perSecond)
        {
            _interval = perSecond > 0 ? TimeSpan.FromSeconds(1 / perSecond) : TimeSpan.Zero;
        }

        /// <summary>How long the caller must wait for its turn, reserving the turn. Exposed for tests.</summary>
        public TimeSpan Reserve(DateTime now)
        {
            if (_interval == TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }

            lock (_gate)
            {
                if (_next < now)
                {
                    _next = now;
                }

                TimeSpan wait = _next - now;
                _next += _interval;
                return wait;
            }
        }

        public async Task WaitAsync(CancellationToken cancellationToken)
        {
            TimeSpan wait = Reserve(DateTime.UtcNow);
            if (wait > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(wait, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // The caller checks the token.
                }
            }
        }
    }
}
