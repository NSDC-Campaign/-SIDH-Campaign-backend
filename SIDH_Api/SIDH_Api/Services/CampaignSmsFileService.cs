using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Services
{
    /// <inheritdoc cref="ICampaignSmsFileService"/>
    public sealed class CampaignSmsFileService : ICampaignSmsFileService
    {
        /// <summary>People prepared between two looks at Pause and Stop. A few seconds of work.</summary>
        private const int Chunk = 5000;

        private const int CommandTimeoutSeconds = 300;

        /// <summary>Tata Tele refuses a file of 5 MB or more; checked once more on the finished file.</summary>
        private const int GatewayLimitBytes = 5_000_000;

        /// <summary>Added to the longest possible upload before one without an answer is taken as lost.</summary>
        private static readonly TimeSpan UploadGrace = TimeSpan.FromMinutes(5);

        private readonly SidhContext _db;
        private readonly ISmsProviderResolver _providers;
        private readonly ISidhCandidateService _sidh;
        private readonly ICampaignRecipientService _recipients;
        private readonly ISuppressionService _suppressions;
        private readonly INumberFlagService _flags;
        private readonly ICampaignSkipService _skips;
        private readonly ITemplateRenderer _renderer;
        private readonly IStateService _states;
        private readonly IAuditService _audit;
        private readonly AppSettings _app;
        private readonly CampaignRunSettings _settings;
        private readonly ILogger<CampaignSmsFileService> _logger;

        public CampaignSmsFileService(
            SidhContext db,
            ISmsProviderResolver providers,
            ISidhCandidateService sidh,
            ICampaignRecipientService recipients,
            ISuppressionService suppressions,
            INumberFlagService flags,
            ICampaignSkipService skips,
            ITemplateRenderer renderer,
            IStateService states,
            IAuditService audit,
            IOptions<AppSettings> app,
            IOptions<CampaignRunSettings> settings,
            ILogger<CampaignSmsFileService> logger)
        {
            _db = db;
            _providers = providers;
            _sidh = sidh;
            _recipients = recipients;
            _suppressions = suppressions;
            _flags = flags;
            _skips = skips;
            _renderer = renderer;
            _states = states;
            _audit = audit;
            _app = app.Value;
            _settings = settings.Value;
            _logger = logger;
        }

        // ------------------------------------------------------------------ before a send

        public async Task<SmsFilePlanResult> PlanAsync(Campaign campaign, CancellationToken cancellationToken = default)
        {
            ResolvedSmsProvider resolved = await _providers.ResolveAsync(cancellationToken: cancellationToken);
            if (resolved.Provider is not IBulkSmsProvider provider)
            {
                return new SmsFilePlanResult(false, null, null);
            }

            SmsFilePlanResult Problem(string text) => new(true, null, text);

            List<CampaignSmsText> chosen = await CampaignSmsText.LoadAsync(_db, campaign.CampaignId, cancellationToken);
            if (chosen.Count == 0)
            {
                return Problem("This campaign has no SMS template. Open it with Edit on the Campaigns list to choose one. If this campaign has already been started, create a new one instead.");
            }

            var texts = new List<SmsFileText>(chosen.Count);
            foreach (CampaignSmsText choice in chosen)
            {
                if (TextProblem(choice) is { } problem)
                {
                    return Problem(problem);
                }

                SmsTemplateLanguage text = choice.Text!;
                texts.Add(new SmsFileText(
                    new BulkSmsTemplate(text.DltTemplateId!.Trim(), TataBulkSmsProvider.ToTataText(text.TemplateContent), choice.Language),
                    choice.TemplateName, text.TemplateContent, TemplateRenderer.VariablesInOrder(text.TemplateContent)));
            }

            if (texts.Any(t => UsesFormLink(t.Variables)) && TemplateVariables.FormLinkUrl(_app.PublicBaseUrl, _app.ShortLinkBase, ShortLinkCode.New()).Length == 0)
            {
                return Problem("The form link's address is not set (App Service setting App__ShortLinkBase or App__PublicBaseUrl).");
            }

            if (provider.SetupProblem is { } setup)
            {
                return Problem(setup);
            }

            return new SmsFilePlanResult(
                true, new SmsFilePlan(provider, texts, await _states.GetStateLanguageMapAsync(cancellationToken)), null);
        }

        /// <summary>Why the template chosen for a language cannot be sent, in plain words; null when it can.</summary>
        private string? TextProblem(CampaignSmsText choice)
        {
            string which = $"The SMS template '{choice.TemplateName}' for language '{choice.Language}'";
            if (choice.Text is not { } text)
            {
                return $"{which} is no longer available. Open the campaign with Edit to choose another.";
            }

            if (string.IsNullOrWhiteSpace(text.DltTemplateId))
            {
                return $"{which} has no DLT template ID. Open the campaign with Edit to choose one from Tata Tele's list.";
            }

            if (TataBulkSmsProvider.TextProblem(text.TemplateContent, choice.Language) is { } problem)
            {
                return $"{which} cannot be used: {problem}.";
            }

            IReadOnlyList<string> unknown = _renderer.FindUnknownVariables(text.TemplateContent);
            return unknown.Count > 0
                ? $"{which} uses {{{{{unknown[0]}}}}}, which is not known here, so it cannot be filled in."
                : null;
        }

        public async Task<ServiceResult<CampaignSmsCheckResponse>> CheckAsync(int campaignId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignSmsCheckResponse>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            SmsFilePlanResult result = await PlanAsync(campaign, cancellationToken);
            var response = new CampaignSmsCheckResponse
            {
                ByFile = result.ByFile,
                Problem = result.Problem ?? (result.ByFile ? await BlockedByFileAsync(campaignId, cancellationToken) : null),
                PeoplePerFile = result.Plan?.Provider.PeoplePerFile ?? 0,
            };

            if (result.Plan is { } plan)
            {
                IReadOnlyDictionary<string, string> names = await LanguageNamesAsync(cancellationToken);
                var example = TemplateVariables.Approved.ToDictionary(v => v, v => (string?)$"[{v}]", StringComparer.OrdinalIgnoreCase);
                example[TemplateVariables.FormLink] = TemplateVariables.FormLinkUrl(_app.PublicBaseUrl, _app.ShortLinkBase, "abcdefgh2345");
                response.Messages = plan.Texts.Select(t => new CampaignSmsMessageResponse
                {
                    Language = t.Template.Language,
                    LanguageName = names.GetValueOrDefault(t.Template.Language, t.Template.Language),
                    TemplateName = t.TemplateName,
                    Message = _renderer.Render(t.Content, example),
                }).OrderBy(m => m.LanguageName, StringComparer.Ordinal).ToList();
            }

            return ServiceResult<CampaignSmsCheckResponse>.Ok(response);
        }

        public async Task<CampaignSmsCountResponse> CountAsync(
            SmsFilePlan plan, IReadOnlyList<SidhCandidate> people, CancellationToken cancellationToken = default)
        {
            IReadOnlyDictionary<string, string> names = await LanguageNamesAsync(cancellationToken);
            List<string> available = plan.Texts.Select(t => t.Template.Language).ToList();
            var counts = new Dictionary<(string Language, string State), int>();
            var stateNames = new Dictionary<string, string>();
            int withoutLanguage = 0;
            int withoutNumber = 0;
            foreach (SidhCandidate person in people)
            {
                if (TataBulkSmsProvider.ToBulkNumber(person.MobileNumber) is null)
                {
                    withoutNumber++;
                    continue;
                }

                if (SmsLanguage.For(person, available, plan.StateLanguages) is not { } language)
                {
                    withoutLanguage++;
                    continue;
                }

                string state = SmsFileGroups.StateKey(person.State);
                stateNames.TryAdd(state, state.Length == 0 ? "State not known" : person.State!.Trim());
                counts[(language, state)] = counts.GetValueOrDefault((language, state)) + 1;
            }

            List<CampaignSmsPlanRow> rows = SmsFileGroups
                .Order(counts.Select(c => new SmsStateCount(c.Key.Language, c.Key.State, c.Value)), plan.Provider.SmallStatePeople)
                .Select(g => new CampaignSmsPlanRow
                {
                    LanguageName = names.GetValueOrDefault(g.Language, g.Language),
                    States = g.States.Select(s => new CampaignSmsPlanState { State = stateNames[s.State], People = s.People }).ToList(),
                    People = g.People,
                    Files = g.Files(plan.Provider.PeoplePerFile),
                }).ToList();
            return new CampaignSmsCountResponse
            {
                People = rows.Sum(r => r.People),
                Files = rows.Sum(r => r.Files),
                WithoutLanguage = withoutLanguage,
                WithoutNumber = withoutNumber,
                SmallStatePeople = plan.Provider.SmallStatePeople,
                Plan = rows,
            };
        }

        private async Task<IReadOnlyDictionary<string, string>> LanguageNamesAsync(CancellationToken cancellationToken)
        {
            var rows = await _db.Languages.AsNoTracking().Where(l => l.LanguageCode != null)
                .Select(l => new { l.LanguageCode, l.LanguageName }).ToListAsync(cancellationToken);
            return rows.GroupBy(r => r.LanguageCode!.Trim(), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().LanguageName ?? g.Key, StringComparer.OrdinalIgnoreCase);
        }

        // ------------------------------------------------------------------ sending

        public async Task<(SmsFileRunEnd End, string? Reason)> SendAsync(
            CampaignRun run, Campaign campaign, SmsFilePlan plan, ExecuteCampaignRequest request, List<string> queue,
            string owner, CancellationToken stoppingToken)
        {
            _db.Database.SetCommandTimeout(CommandTimeoutSeconds);

            // Every language's template is checked with Tata before anything is built, so a problem with one of them does
            // not leave half the campaign sent. Each is sent in Tata's own exact words.
            var approved = new Dictionary<string, BulkSmsTemplate>(StringComparer.OrdinalIgnoreCase);
            foreach (SmsFileText text in plan.Texts)
            {
                (BulkSmsTemplate? template, string? problem) = await plan.Provider.CheckTemplateAsync(text.Template, stoppingToken);
                if (template is null)
                {
                    return (SmsFileRunEnd.Halted, problem);
                }

                approved[text.Template.Language] = template;
            }

            var tickedWrongNumbers = new HashSet<string>(
                (request.IncludeWrongNumberReferenceIds ?? new List<string>()).Select(r => r.Trim()), StringComparer.OrdinalIgnoreCase);

            if (await SplitAsync(run, campaign, plan, queue, owner, stoppingToken) is not { } parts)
            {
                return (SmsFileRunEnd.LetGo, null);
            }

            foreach ((SmsFileText text, List<string> people) in parts)
            {
                (SmsFileRunEnd end, string? reason) = await SendGroupAsync(
                    run, campaign, plan, text, approved[text.Template.Language], people, tickedWrongNumbers, owner, stoppingToken);
                if (end != SmsFileRunEnd.Done)
                {
                    return (end, reason);
                }
            }

            return (SmsFileRunEnd.Done, null);
        }

        /// <summary>
        /// The queue split into the groups that share files, in the order they go out (see SmsFileGroups). People without a
        /// valid number, or whose language the campaign does not have, are recorded as skipped and so do not count towards
        /// the size of their state. Null when the run is no longer to be sent.
        /// </summary>
        private async Task<List<(SmsFileText Text, List<string> People)>?> SplitAsync(
            CampaignRun run, Campaign campaign, SmsFilePlan plan, List<string> queue, string owner, CancellationToken stoppingToken)
        {
            List<string> available = plan.Texts.Select(t => t.Template.Language).ToList();
            var byState = new Dictionary<(string Language, string State), List<string>>();
            foreach (string[] ids in queue.Chunk(Chunk))
            {
                if (stoppingToken.IsCancellationRequested || !await StillRunningAsync(run, owner))
                {
                    return null;
                }

                IReadOnlyDictionary<string, SidhCandidate> found = await _sidh.FindAsync(ids, stoppingToken);
                var skipped = new List<SkipEntry>();
                foreach (string id in ids)
                {
                    if (!found.TryGetValue(id, out SidhCandidate? candidate))
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.NotSent, "No longer in the candidate list."));
                    }
                    else if (TataBulkSmsProvider.ToBulkNumber(candidate.MobileNumber) is null)
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.NoMobile, null, candidate.StateId));
                    }
                    else if (SmsLanguage.For(candidate, available, plan.StateLanguages) is { } language)
                    {
                        (string, string) key = (language, SmsFileGroups.StateKey(candidate.State));
                        if (!byState.TryGetValue(key, out List<string>? same))
                        {
                            byState[key] = same = new List<string>();
                        }

                        same.Add(id);
                    }
                    else
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.NotSent, "This campaign has no SMS in their language.", candidate.StateId));
                    }
                }

                await _skips.RecordAsync(campaign.CampaignId, campaign.Channel, skipped, stoppingToken);
                int notSent = skipped.Count;
                DateTime now = DateTime.UtcNow;
                await _db.CampaignRuns.Where(r => r.CampaignRunId == run.CampaignRunId && r.LeaseOwner == owner)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.NotSent, r => r.NotSent + notSent)
                        .SetProperty(r => r.UpdatedDate, now)
                        .SetProperty(r => r.LeaseUntil, now + _settings.Lease), stoppingToken);
            }

            List<SmsFileGroup> groups = SmsFileGroups.Order(
                byState.Select(s => new SmsStateCount(s.Key.Language, s.Key.State, s.Value.Count)), plan.Provider.SmallStatePeople);
            await SavePlannedFilesAsync(run, groups.Sum(g => g.Files(plan.Provider.PeoplePerFile)), owner, stoppingToken);
            return groups.Select(g => (
                plan.Texts.First(t => t.Template.Language == g.Language),
                g.States.SelectMany(s => byState[(s.Language, s.State)]).ToList())).ToList();
        }

        /// <summary>
        /// Keeps how many files the whole send takes with the run's choices, for its progress card: the ones already there
        /// plus those still to come.
        /// </summary>
        private async Task SavePlannedFilesAsync(CampaignRun run, int toCome, string owner, CancellationToken cancellationToken)
        {
            int there = await _db.CampaignSmsFiles
                .CountAsync(f => f.CampaignRunId == run.CampaignRunId && f.Status != SmsFileStatus.Failed, cancellationToken);
            string json = PlannedSmsFiles.Write(run.RequestJson, there + toCome);
            await _db.CampaignRuns.Where(r => r.CampaignRunId == run.CampaignRunId && r.LeaseOwner == owner)
                .ExecuteUpdateAsync(s => s.SetProperty(r => r.RequestJson, json), cancellationToken);
        }

        /// <summary>Sends one group of people, who all get the same language, in as many files as needed.</summary>
        private async Task<(SmsFileRunEnd End, string? Reason)> SendGroupAsync(
            CampaignRun run, Campaign campaign, SmsFilePlan plan, SmsFileText text, BulkSmsTemplate template, List<string> queue,
            HashSet<string> tickedWrongNumbers, string owner, CancellationToken stoppingToken)
        {
            int position = 0;
            while (position < queue.Count)
            {
                var file = new CampaignSmsFile
                {
                    CampaignRunId = run.CampaignRunId,
                    FileNumber = 1 + (await _db.CampaignSmsFiles.Where(f => f.CampaignRunId == run.CampaignRunId)
                        .MaxAsync(f => (int?)f.FileNumber, stoppingToken) ?? 0),
                    Status = SmsFileStatus.Preparing,
                    Language = template.Language,
                    DltTemplateId = template.DltTemplateId,
                    CreatedDate = DateTime.UtcNow,
                };
                _db.CampaignSmsFiles.Add(file);
                await _db.SaveChangesAsync(stoppingToken);
                _db.Entry(file).State = EntityState.Detached;

                PreparedFile? prepared;
                try
                {
                    prepared = await PrepareAsync(run, campaign, plan, text, file, queue, position, tickedWrongNumbers, owner, stoppingToken);
                }
                catch
                {
                    // Nothing was uploaded: the row goes, and the people are prepared again on the next try.
                    await DiscardAsync(file);
                    throw;
                }

                if (prepared is null)
                {
                    await DiscardAsync(file);
                    return (SmsFileRunEnd.LetGo, null);
                }

                position = prepared.NextPosition;
                if (prepared.People.Count == 0)
                {
                    // Nobody in this stretch could be sent to (no valid numbers).
                    await DiscardAsync(file);
                    continue;
                }

                if (prepared.Bytes.Length >= GatewayLimitBytes)
                {
                    await DiscardAsync(file);
                    return (SmsFileRunEnd.Halted, $"File {file.FileNumber} is {prepared.Bytes.Length / 1_000_000.0:0.0} MB, over Tata Tele's 5 MB limit. "
                        + "Lower TataBulkSms__PeoplePerFile, then resume. Nothing in it was sent.");
                }

                if (!await BeginUploadAsync(run, file, prepared, plan.Provider.UploadTimeout, owner))
                {
                    _logger.LogInformation("Run {RunId}: file {Number} was not uploaded; the send was paused, stopped or taken over.",
                        run.CampaignRunId, file.FileNumber);
                    await DiscardAsync(file);
                    return (SmsFileRunEnd.LetGo, null);
                }

                // From here the file must get an outcome: the upload is not cut short by a shutdown.
                string name = $"campaign-{campaign.CampaignId}-file-{file.FileNumber}.xlsx";
                BulkSmsResult result = await plan.Provider.SendFileAsync(template, prepared.Bytes, name, CancellationToken.None);
                switch (result.Outcome)
                {
                    case BulkSmsOutcome.Accepted:
                        await MarkSentAsync(run.CampaignRunId, run.StartLogId, campaign.CampaignId, file.CampaignSmsFileId, result.ProviderCampaignId, null, DateTime.UtcNow);
                        break;

                    case BulkSmsOutcome.NotSent:
                        await MarkNotSentAsync(file.CampaignSmsFileId, result.Error, null);
                        return (SmsFileRunEnd.Halted, $"File {file.FileNumber} was not sent. {result.Error}");

                    default:
                        await _db.CampaignSmsFiles
                            .Where(f => f.CampaignSmsFileId == file.CampaignSmsFileId && f.Status == SmsFileStatus.Preparing)
                            .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, SmsFileStatus.Unconfirmed)
                                .SetProperty(f => f.ErrorMessage, Clip(result.Error)), CancellationToken.None);
                        return (SmsFileRunEnd.Halted, UnconfirmedMessage(file.FileNumber));
                }

                if (stoppingToken.IsCancellationRequested)
                {
                    return (SmsFileRunEnd.LetGo, null);
                }
            }

            return (SmsFileRunEnd.Done, null);
        }

        private sealed record Person(string ReferenceId, string Token);

        private sealed record PreparedFile(byte[] Bytes, List<Person> People, int NextPosition);

        /// <summary>
        /// Builds one file from the queue: until it has enough people, reaches the size limit or the queue ends. Null when
        /// the run is no longer to be sent (paused, stopped, taken over, server stopping).
        /// </summary>
        private async Task<PreparedFile?> PrepareAsync(
            CampaignRun run, Campaign campaign, SmsFilePlan plan, SmsFileText text, CampaignSmsFile file, List<string> queue, int position,
            HashSet<string> tickedWrongNumbers, string owner, CancellationToken stoppingToken)
        {
            // Read again for every file: a large send can take a while, and these can change meanwhile.
            HashSet<string> optedOut = await _suppressions.GetSuppressedAsync(SuppressionChannel.Sms, stoppingToken);
            Dictionary<string, NumberFlagInfo> wrongNumbers = await _flags.GetFlaggedAsync(SuppressionChannel.Sms, stoppingToken);

            int perFile = plan.Provider.PeoplePerFile;
            var people = new List<Person>(Math.Min(perFile, queue.Count - position));
            using var writer = new SmsFileWriter();

            while (position < queue.Count && writer.Rows < perFile)
            {
                if (stoppingToken.IsCancellationRequested || !await StillRunningAsync(run, owner))
                {
                    return null;
                }

                int take = Math.Min(Math.Min(Chunk, perFile - writer.Rows), queue.Count - position);

                // Would the next stretch, at the average size so far, pass the size limit?
                if (writer.Rows > 0 && writer.Size + writer.Size * take / writer.Rows > plan.Provider.MaxFileBytes)
                {
                    break;
                }

                List<string> ids = queue.GetRange(position, take);
                IReadOnlyDictionary<string, SidhCandidate> found = await _sidh.FindAsync(ids, stoppingToken);

                var skipped = new List<SkipEntry>();
                var ready = new List<(SidhCandidate Candidate, string Number)>(take);
                foreach (string id in ids)
                {
                    if (!found.TryGetValue(id, out SidhCandidate? candidate))
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.NotSent, "No longer in the candidate list."));
                    }
                    else if (optedOut.Contains(id))
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.OptedOut, null, candidate.StateId));
                    }
                    else if (wrongNumbers.ContainsKey(id) && !tickedWrongNumbers.Contains(id))
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.WrongNumber, null, candidate.StateId));
                    }
                    else if (TataBulkSmsProvider.ToBulkNumber(candidate.MobileNumber) is not { } number)
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.NoMobile, null, candidate.StateId));
                    }
                    else if (MissingValue(text.Variables, candidate) is { } missing)
                    {
                        skipped.Add(new SkipEntry(id, SkipReason.NotSent, $"No value for {missing} in the message.", candidate.StateId));
                    }
                    else
                    {
                        ready.Add((candidate, number));
                    }
                }

                // The recipient row (with its link code and the language the form opens in) comes before anything is sent.
                Dictionary<string, string> tokens = await EnsureTokensAsync(
                    campaign.CampaignId, ready.Select(r => r.Candidate.ReferenceId).ToList(), text.Template.Language, run.StartedBy, stoppingToken);
                foreach ((SidhCandidate candidate, string number) in ready)
                {
                    string token = tokens[candidate.ReferenceId];
                    writer.AddRow(number, Values(text.Variables, candidate, token));
                    people.Add(new Person(candidate.ReferenceId, token));
                }

                await _skips.RecordAsync(campaign.CampaignId, campaign.Channel, skipped, stoppingToken);

                position += take;
                int notSent = skipped.Count;
                DateTime now = DateTime.UtcNow;
                await _db.CampaignRuns.Where(r => r.CampaignRunId == run.CampaignRunId && r.LeaseOwner == owner)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.NotSent, r => r.NotSent + notSent)
                        .SetProperty(r => r.LastError, (string?)null)
                        .SetProperty(r => r.UpdatedDate, now)
                        .SetProperty(r => r.LeaseUntil, now + _settings.Lease), stoppingToken);
                await _db.CampaignSmsFiles.Where(f => f.CampaignSmsFileId == file.CampaignSmsFileId)
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.PeopleCount, people.Count), stoppingToken);
            }

            byte[] bytes = people.Count == 0 ? Array.Empty<byte>() : writer.Finish();
            _logger.LogInformation("Run {RunId}: file {Number} is ready with {People} people ({Kb} KB).",
                run.CampaignRunId, file.FileNumber, people.Count, bytes.Length / 1024);
            return new PreparedFile(bytes, people, position);
        }

        private async Task<bool> StillRunningAsync(CampaignRun run, string owner)
        {
            var now = await _db.CampaignRuns.AsNoTracking()
                .Where(r => r.CampaignRunId == run.CampaignRunId)
                .Select(r => new { r.Status, r.LeaseOwner, CampaignStatus = r.Campaign.Status })
                .FirstOrDefaultAsync();
            return now is not null && now.Status == CampaignRunStatus.Running && now.LeaseOwner == owner && CampaignStatus.CanSend(now.CampaignStatus);
        }

        /// <summary>
        /// The last moment Pause and Stop still work. In one step: the run must still be running, and the people in the
        /// file are saved with it. False when it is not to be uploaded; nothing is saved then.
        /// </summary>
        private async Task<bool> BeginUploadAsync(CampaignRun run, CampaignSmsFile file, PreparedFile prepared, TimeSpan uploadTimeout, string owner)
        {
            if (!await StillRunningAsync(run, owner))
            {
                return false;
            }

            // Held for longer than the upload can take, so no other server can touch the run meanwhile.
            TimeSpan hold = uploadTimeout + UploadGrace > _settings.Lease ? uploadTimeout + UploadGrace : _settings.Lease;
            using DataTable logs = LogTable(run.CampaignId, file.CampaignSmsFileId, prepared.People);

            IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using IDbContextTransaction tx = await _db.Database.BeginTransactionAsync();

                // A commit whose answer was lost is tried again by the strategy: then it is already done.
                if (await _db.CampaignSmsFiles.AnyAsync(f => f.CampaignSmsFileId == file.CampaignSmsFileId && f.UploadStartedDate != null))
                {
                    return true;
                }

                DateTime now = DateTime.UtcNow;
                int running = await _db.CampaignRuns
                    .Where(r => r.CampaignRunId == run.CampaignRunId && r.Status == CampaignRunStatus.Running && r.LeaseOwner == owner)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.LeaseUntil, now + hold).SetProperty(r => r.UpdatedDate, now));
                if (running == 0)
                {
                    return false;
                }

                int marked = await _db.CampaignSmsFiles
                    .Where(f => f.CampaignSmsFileId == file.CampaignSmsFileId && f.Status == SmsFileStatus.Preparing)
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.UploadStartedDate, now)
                        .SetProperty(f => f.PeopleCount, prepared.People.Count)
                        .SetProperty(f => f.FileSizeBytes, prepared.Bytes.Length));
                if (marked == 0)
                {
                    return false;
                }

                using (var bulk = new SqlBulkCopy((SqlConnection)_db.Database.GetDbConnection(), SqlBulkCopyOptions.CheckConstraints, (SqlTransaction)tx.GetDbTransaction())
                {
                    DestinationTableName = "dbo.SMSLogs",
                    BulkCopyTimeout = CommandTimeoutSeconds,
                    BatchSize = 10000,
                })
                {
                    foreach (DataColumn column in logs.Columns)
                    {
                        bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
                    }

                    await bulk.WriteToServerAsync(logs);
                }

                await tx.CommitAsync();
                return true;
            });
        }

        private static DataTable LogTable(int campaignId, int fileId, List<Person> people)
        {
            var table = new DataTable();
            table.Columns.Add("CampaignId", typeof(int));
            table.Columns.Add("ReferenceId", typeof(string));
            table.Columns.Add("Token", typeof(string));
            table.Columns.Add("DeliveryStatus", typeof(string));
            table.Columns.Add("CampaignSmsFileId", typeof(int));
            foreach (Person person in people)
            {
                table.Rows.Add(campaignId, person.ReferenceId, person.Token, SmsStatus.Pending, fileId);
            }

            return table;
        }

        /// <summary>The file went out: its people are marked sent, and the run's count goes up. Does nothing the second time.</summary>
        private async Task<bool> MarkSentAsync(
            int runId, long startLogId, int campaignId, int fileId, string? providerCampaignId, int? resolvedBy, DateTime sentDate)
        {
            IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using IDbContextTransaction tx = await _db.Database.BeginTransactionAsync();
                DateTime now = DateTime.UtcNow;
                int changed = await _db.CampaignSmsFiles
                    .Where(f => f.CampaignSmsFileId == fileId && f.UploadStartedDate != null
                                && (f.Status == SmsFileStatus.Preparing || f.Status == SmsFileStatus.Unconfirmed))
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, SmsFileStatus.Submitted)
                        .SetProperty(f => f.ProviderCampaignId, providerCampaignId)
                        .SetProperty(f => f.SubmittedDate, sentDate)
                        .SetProperty(f => f.ErrorMessage, (string?)null)
                        .SetProperty(f => f.ResolvedBy, resolvedBy)
                        .SetProperty(f => f.ResolvedDate, resolvedBy == null ? (DateTime?)null : now));
                if (changed == 0)
                {
                    return false;
                }

                // Only log rows written since the run began are looked through (the table can hold crores).
                int people = await _db.Smslogs
                    .Where(l => l.CampaignId == campaignId && l.SmslogId > startLogId && l.CampaignSmsFileId == fileId)
                    .ExecuteUpdateAsync(s => s.SetProperty(l => l.DeliveryStatus, SmsStatus.Sent)
                        .SetProperty(l => l.SentDate, sentDate)
                        .SetProperty(l => l.MessageId, providerCampaignId));
                await _db.CampaignRecipients
                    .Where(r => r.CampaignId == campaignId
                                && _db.Smslogs.Any(l => l.CampaignId == campaignId && l.SmslogId > startLogId
                                                        && l.CampaignSmsFileId == fileId && l.ReferenceId == r.ReferenceId))
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.DeliveryStatus, SmsStatus.Sent)
                        .SetProperty(r => r.SentDate, r => r.SentDate ?? sentDate));
                await _db.CampaignRuns.Where(r => r.CampaignRunId == runId)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Sent, r => r.Sent + people)
                        .SetProperty(r => r.UpdatedDate, now)
                        .SetProperty(r => r.LastError, (string?)null));
                await tx.CommitAsync();
                return true;
            });
        }

        /// <summary>The file certainly did not go out: its people are no longer logged, so they are sent to again.</summary>
        private async Task<bool> MarkNotSentAsync(int fileId, string? error, int? resolvedBy)
        {
            var scope = await _db.CampaignSmsFiles.AsNoTracking().Where(f => f.CampaignSmsFileId == fileId)
                .Select(f => new { f.CampaignRun.CampaignId, f.CampaignRun.StartLogId }).FirstAsync();
            IExecutionStrategy strategy = _db.Database.CreateExecutionStrategy();
            return await strategy.ExecuteAsync(async () =>
            {
                await using IDbContextTransaction tx = await _db.Database.BeginTransactionAsync();
                DateTime now = DateTime.UtcNow;
                int changed = await _db.CampaignSmsFiles
                    .Where(f => f.CampaignSmsFileId == fileId && (f.Status == SmsFileStatus.Preparing || f.Status == SmsFileStatus.Unconfirmed))
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, SmsFileStatus.Failed)
                        .SetProperty(f => f.ErrorMessage, Clip(error))
                        .SetProperty(f => f.ResolvedBy, resolvedBy)
                        .SetProperty(f => f.ResolvedDate, resolvedBy == null ? (DateTime?)null : now));
                if (changed == 0)
                {
                    return false;
                }

                await _db.Smslogs
                    .Where(l => l.CampaignId == scope.CampaignId && l.SmslogId > scope.StartLogId && l.CampaignSmsFileId == fileId)
                    .ExecuteDeleteAsync();
                await tx.CommitAsync();
                return true;
            });
        }

        /// <summary>Drops the row of a file that was never uploaded.</summary>
        private Task DiscardAsync(CampaignSmsFile file) =>
            _db.CampaignSmsFiles
                .Where(f => f.CampaignSmsFileId == file.CampaignSmsFileId && f.Status == SmsFileStatus.Preparing && f.UploadStartedDate == null)
                .ExecuteDeleteAsync(CancellationToken.None);

        /// <summary>Recipients for these candidates (made where missing) and their link codes.</summary>
        private async Task<Dictionary<string, string>> EnsureTokensAsync(
            int campaignId, List<string> referenceIds, string language, int userId, CancellationToken cancellationToken)
        {
            var languages = referenceIds.ToDictionary(r => r, _ => language, StringComparer.OrdinalIgnoreCase);
            await _recipients.EnsureRecipientsAsync(campaignId, referenceIds, userId, languages, cancellationToken);

            var tokens = new Dictionary<string, string>(referenceIds.Count, StringComparer.OrdinalIgnoreCase);
            foreach (string[] slice in referenceIds.Chunk(1000))
            {
                var rows = await _db.CampaignRecipients.AsNoTracking()
                    .Where(r => r.CampaignId == campaignId && slice.Contains(r.ReferenceId))
                    .Select(r => new { r.ReferenceId, r.Token })
                    .ToListAsync(cancellationToken);
                foreach (var row in rows)
                {
                    tokens[row.ReferenceId] = row.Token;
                }
            }

            return tokens;
        }

        // ------------------------------------------------------------------ after a send that went wrong

        public async Task<string?> RecoverAsync(int runId, CancellationToken cancellationToken = default)
        {
            // This worker has only just taken the run, so whoever was preparing or uploading before is gone.
            await _db.CampaignSmsFiles
                .Where(f => f.CampaignRunId == runId && f.Status == SmsFileStatus.Preparing && f.UploadStartedDate == null)
                .ExecuteDeleteAsync(cancellationToken);
            int lost = await _db.CampaignSmsFiles
                .Where(f => f.CampaignRunId == runId && f.Status == SmsFileStatus.Preparing)
                .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, SmsFileStatus.Unconfirmed)
                    .SetProperty(f => f.ErrorMessage, LostUploadMessage), cancellationToken);
            if (lost > 0)
            {
                _logger.LogError("Run {RunId}: {Count} upload(s) had no answer recorded and are now Unconfirmed.", runId, lost);
            }

            int? number = await _db.CampaignSmsFiles.AsNoTracking()
                .Where(f => f.CampaignRunId == runId && f.Status == SmsFileStatus.Unconfirmed)
                .OrderBy(f => f.FileNumber).Select(f => (int?)f.FileNumber).FirstOrDefaultAsync(cancellationToken);
            return number is int n ? UnconfirmedMessage(n) : null;
        }

        public async Task<string?> BlockedByFileAsync(int campaignId, CancellationToken cancellationToken = default)
        {
            List<CampaignSmsFile> open = await _db.CampaignSmsFiles.AsNoTracking()
                .Where(f => f.CampaignRun.CampaignId == campaignId
                            && (f.Status == SmsFileStatus.Unconfirmed || (f.Status == SmsFileStatus.Preparing && f.UploadStartedDate != null)))
                .OrderBy(f => f.CampaignSmsFileId)
                .ToListAsync(cancellationToken);
            await MarkLostAsync(open, cancellationToken);
            CampaignSmsFile? unconfirmed = open.FirstOrDefault(f => f.Status == SmsFileStatus.Unconfirmed);
            return unconfirmed is not null ? UnconfirmedMessage(unconfirmed.FileNumber)
                : open.Count > 0 ? "A file is being uploaded to Tata Tele right now. Please wait for it to finish."
                : null;
        }

        public async Task<SmsFileProgress> GetProgressAsync(int runId, CancellationToken cancellationToken = default)
        {
            List<CampaignSmsFile> files = await _db.CampaignSmsFiles.AsNoTracking()
                .Where(f => f.CampaignRunId == runId).OrderBy(f => f.FileNumber).ToListAsync(cancellationToken);
            await MarkLostAsync(files, cancellationToken);
            ResolvedSmsProvider resolved = await _providers.ResolveAsync(cancellationToken: cancellationToken);
            var run = await _db.CampaignRuns.AsNoTracking().Where(r => r.CampaignRunId == runId)
                .Select(r => new { Languages = r.Campaign.CampaignSmsTemplates.Count, r.RequestJson }).FirstOrDefaultAsync(cancellationToken);
            return new SmsFileProgress(
                files, (resolved.Provider as IBulkSmsProvider)?.PeoplePerFile, run?.Languages ?? 0, await LanguageNamesAsync(cancellationToken),
                PlannedSmsFiles.Read(run?.RequestJson));
        }

        /// <summary>
        /// An upload far older than any upload can take belongs to a server that stopped. Needed for a send that was
        /// paused or stopped meanwhile: no worker takes that one up again to notice.
        /// </summary>
        private async Task MarkLostAsync(List<CampaignSmsFile> files, CancellationToken cancellationToken)
        {
            List<CampaignSmsFile> uploading = files.Where(f => f.Status == SmsFileStatus.Preparing && f.UploadStartedDate != null).ToList();
            if (uploading.Count == 0)
            {
                return;
            }

            ResolvedSmsProvider resolved = await _providers.ResolveAsync(cancellationToken: cancellationToken);
            TimeSpan longest = (resolved.Provider as IBulkSmsProvider)?.UploadTimeout ?? TimeSpan.FromMinutes(45);
            DateTime cutoff = DateTime.UtcNow - longest - UploadGrace;
            foreach (CampaignSmsFile file in uploading.Where(f => f.UploadStartedDate < cutoff))
            {
                await _db.CampaignSmsFiles
                    .Where(f => f.CampaignSmsFileId == file.CampaignSmsFileId && f.Status == SmsFileStatus.Preparing)
                    .ExecuteUpdateAsync(s => s.SetProperty(f => f.Status, SmsFileStatus.Unconfirmed)
                        .SetProperty(f => f.ErrorMessage, LostUploadMessage), cancellationToken);
                file.Status = SmsFileStatus.Unconfirmed;
                file.ErrorMessage = LostUploadMessage;
            }
        }

        public async Task<ServiceResult<string>> ResolveAsync(
            int campaignId, int runId, int fileId, bool wasSent, int userId, CancellationToken cancellationToken = default)
        {
            CampaignSmsFile? file = await _db.CampaignSmsFiles.AsNoTracking().Include(f => f.CampaignRun).ThenInclude(r => r.Campaign)
                .FirstOrDefaultAsync(f => f.CampaignSmsFileId == fileId && f.CampaignRunId == runId && f.CampaignRun.CampaignId == campaignId, cancellationToken);
            if (file is null)
            {
                return ServiceResult<string>.Fail("That file was not found.", StatusCodes.Status404NotFound);
            }

            _db.Database.SetCommandTimeout(CommandTimeoutSeconds);
            bool changed = file.Status == SmsFileStatus.Unconfirmed && (wasSent
                ? await MarkSentAsync(runId, file.CampaignRun.StartLogId, campaignId, fileId, null, userId, file.UploadStartedDate ?? DateTime.UtcNow)
                : await MarkNotSentAsync(fileId, "Checked on the Tata Tele portal: not received there. Its people are sent to again.", userId));
            if (!changed)
            {
                return ServiceResult<string>.Fail("This file already has an answer. Refresh the page.", StatusCodes.Status409Conflict);
            }

            await _audit.LogAsync(userId, wasSent ? "SmsFileMarkedSent" : "SmsFileSendAgain", nameof(CampaignRun), runId.ToString(), cancellationToken,
                detail: $"file {file.FileNumber}; {file.PeopleCount} people");

            // The send waited only for this answer, so it carries on, unless it was stopped or paused, or another file is open.
            bool goesOn = file.CampaignRun.Status == CampaignRunStatus.Halted
                && CampaignStatus.CanSend(file.CampaignRun.Campaign.Status)
                && await BlockedByFileAsync(campaignId, cancellationToken) is null
                && await _db.CampaignRuns.Where(r => r.CampaignRunId == runId && r.Status == CampaignRunStatus.Halted)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, CampaignRunStatus.Running)
                        .SetProperty(r => r.StoppedReason, (string?)null)
                        .SetProperty(r => r.LeaseOwner, (string?)null)
                        .SetProperty(r => r.LeaseUntil, (DateTime?)null)
                        .SetProperty(r => r.UpdatedDate, DateTime.UtcNow), cancellationToken) == 1;

            string message = $"File {file.FileNumber} is marked as {(wasSent ? "sent" : "not sent")}.";
            return ServiceResult<string>.Ok(message, goesOn
                ? message + (wasSent ? " Sending carries on with anyone left." : " Its people are being sent to again.")
                : message);
        }

        // ------------------------------------------------------------------ test SMS

        public async Task<ServiceResult<string>> SendTestAsync(
            int campaignId, string? mobileNumber, string? language, int userId, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking().FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<string>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            if (!string.Equals(campaign.Channel, CampaignChannel.Sms, StringComparison.OrdinalIgnoreCase))
            {
                return ServiceResult<string>.Fail("A test SMS is for SMS campaigns only.", StatusCodes.Status400BadRequest);
            }

            if (!CampaignStatus.CanSend(campaign.Status))
            {
                return ServiceResult<string>.Fail(CampaignStatus.SendBlockedMessage(campaign.Status), StatusCodes.Status409Conflict);
            }

            if (TataBulkSmsProvider.ToBulkNumber(mobileNumber) is not { } number)
            {
                return ServiceResult<string>.Fail("Enter a valid Indian mobile number (10 digits).", StatusCodes.Status400BadRequest);
            }

            SmsFilePlanResult result = await PlanAsync(campaign, cancellationToken);
            if (result.Plan is not { } plan)
            {
                return ServiceResult<string>.Fail(result.Problem ?? "The active SMS gateway has no test send.", StatusCodes.Status400BadRequest);
            }

            SmsFileText? text = string.IsNullOrWhiteSpace(language)
                ? (plan.Texts.Count == 1 ? plan.Texts[0] : null)
                : plan.Texts.FirstOrDefault(t => string.Equals(t.Template.Language, language.Trim(), StringComparison.OrdinalIgnoreCase));
            if (text is null)
            {
                return ServiceResult<string>.Fail("Choose one of the campaign's languages for the test.", StatusCodes.Status400BadRequest);
            }

            (BulkSmsTemplate? template, string? problem) = await plan.Provider.CheckTemplateAsync(text.Template, cancellationToken);
            if (template is null)
            {
                return ServiceResult<string>.Fail(problem ?? "The template could not be checked.", StatusCodes.Status502BadGateway);
            }

            string token = await TestTokenAsync(campaignId, text.Template.Language, cancellationToken);
            var person = new SidhCandidate { ReferenceId = TestRecipient.For(text.Template.Language), FullName = "Test", State = "Test", Gender = "Test" };
            byte[] file;
            using (var writer = new SmsFileWriter())
            {
                writer.AddRow(number, Values(text.Variables, person, token));
                file = writer.Finish();
            }

            BulkSmsResult sent = await plan.Provider.SendFileAsync(template, file, $"campaign-{campaignId}-test.xlsx", CancellationToken.None);

            // Who tested and how it went; never the number.
            await _audit.LogAsync(userId, "SendTestSms", nameof(Campaign), campaignId.ToString(), CancellationToken.None,
                detail: $"{text.Template.Language}; {sent.Outcome}{(sent.ProviderCampaignId is null ? string.Empty : $"; Tata Tele ID {sent.ProviderCampaignId}")}");

            return sent.Outcome switch
            {
                BulkSmsOutcome.Accepted => ServiceResult<string>.Ok(sent.ProviderCampaignId!,
                    "Test SMS sent. Check that it arrives and that its link opens the form. Answers from a test link are not saved."),
                BulkSmsOutcome.Unknown => ServiceResult<string>.Fail(
                    $"{sent.Error} The test may still arrive: wait a few minutes before trying again.", StatusCodes.Status502BadGateway),
                _ => ServiceResult<string>.Fail(SmsGatewayBusy.Explain(sent.Error ?? "Tata Tele did not accept the test SMS."), StatusCodes.Status502BadGateway),
            };
        }

        /// <summary>The link code of the campaign's stand-in test recipient for this language, made the first time.</summary>
        private async Task<string> TestTokenAsync(int campaignId, string language, CancellationToken cancellationToken)
        {
            string referenceId = TestRecipient.For(language);
            CampaignRecipient? row = await _db.CampaignRecipients.IgnoreQueryFilters()
                .FirstOrDefaultAsync(r => r.CampaignId == campaignId && r.ReferenceId == referenceId, cancellationToken);
            if (row is null)
            {
                row = new CampaignRecipient
                {
                    CampaignId = campaignId,
                    ReferenceId = referenceId,
                    Token = ShortLinkCode.New(),
                    DeliveryStatus = "Test",
                };
                _db.CampaignRecipients.Add(row);
            }

            row.Language = language;
            await _db.SaveChangesAsync(cancellationToken);
            return row.Token;
        }

        // ------------------------------------------------------------------ helpers

        private const string LostUploadMessage = "The server stopped during the upload, so Tata Tele's answer is not known.";

        public static string UnconfirmedMessage(int fileNumber) =>
            $"It is not known whether file {fileNumber} was sent. Look for it on the Tata Tele portal, then choose \"It was sent\" or \"Send again\".";

        private static bool UsesFormLink(IReadOnlyList<string> variables) =>
            variables.Contains(TemplateVariables.FormLink, StringComparer.OrdinalIgnoreCase);

        /// <summary>The first variable of the message this person has no value for (an empty cell would leave a hole in the SMS).</summary>
        private string? MissingValue(IReadOnlyList<string> variables, SidhCandidate candidate)
        {
            if (variables.All(v => string.Equals(v, TemplateVariables.FormLink, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            Dictionary<string, string?> values = TemplateVariables.ForCandidate(candidate, "https://x", "x");
            return variables.FirstOrDefault(v => string.IsNullOrWhiteSpace(values.GetValueOrDefault(v)));
        }

        private List<string> Values(IReadOnlyList<string> variables, SidhCandidate candidate, string token)
        {
            Dictionary<string, string?> values = TemplateVariables.ForCandidate(candidate, _app.PublicBaseUrl, token, _app.ShortLinkBase);
            return variables.Select(v => values.GetValueOrDefault(v) ?? string.Empty).ToList();
        }

        private static string? Clip(string? text) => text is { Length: > 1000 } ? text[..1000] : text;
    }
}
