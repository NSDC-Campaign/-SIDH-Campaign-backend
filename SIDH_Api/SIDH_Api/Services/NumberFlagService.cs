using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Integrations.Smartflo;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Services
{
    public class NumberFlagService : INumberFlagService
    {
        private const string EntityName = "NumberFlag";

        /// <summary>Said when SIDH did not answer: the flags are listed, but without the candidates' states.</summary>
        public const string StatesUnavailable = "SIDH did not answer in time, so the candidates' states are not shown. The flags themselves are complete.";

        private readonly SidhContext _db;
        private readonly IAuditService _audit;
        private readonly ISidhCandidateService _sidh;
        private readonly SmartfloSettings _smartflo;
        private readonly ILogger<NumberFlagService> _logger;

        public NumberFlagService(
            SidhContext db,
            IAuditService audit,
            ISidhCandidateService sidh,
            IOptions<SmartfloSettings> smartflo,
            ILogger<NumberFlagService> logger)
        {
            _db = db;
            _audit = audit;
            _sidh = sidh;
            _smartflo = smartflo.Value;
            _logger = logger;
        }

        // ------------------------------------------------------------------ checks

        public async Task<Dictionary<string, NumberFlagInfo>> GetFlaggedAsync(string channel, CancellationToken cancellationToken = default)
        {
            // An unknown channel is checked against "All" only; it can never silently skip the check.
            string wanted = SuppressionChannel.Normalise(channel) ?? SuppressionChannel.All;

            var rows = await _db.NumberFlags.AsNoTracking()
                .Where(f => f.ClearedDate == null && (f.Channel == SuppressionChannel.All || f.Channel == wanted))
                .Select(f => new { f.ReferenceId, f.Reason, f.FlaggedDate })
                .ToListAsync(cancellationToken);

            var map = new Dictionary<string, NumberFlagInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in rows.OrderBy(r => r.FlaggedDate))
            {
                map.TryAdd(r.ReferenceId, new NumberFlagInfo(r.Reason, r.FlaggedDate));
            }

            return map;
        }

        public async Task<bool> IsFlaggedAsync(string? referenceId, string channel, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(referenceId))
            {
                return false;
            }

            string wanted = SuppressionChannel.Normalise(channel) ?? SuppressionChannel.All;
            string id = referenceId.Trim();

            return await _db.NumberFlags.AsNoTracking()
                .AnyAsync(f => f.ClearedDate == null
                               && f.ReferenceId == id
                               && (f.Channel == SuppressionChannel.All || f.Channel == wanted), cancellationToken);
        }

        // ------------------------------------------------------------------ dispositions

        public async Task<NumberFlagChange> ApplyDispositionAsync(
            string referenceId, int campaignId, string? callId, string? agent, string? disposition, CancellationToken cancellationToken = default)
        {
            DispositionMeaning meaning = DispositionRules.Classify(
                disposition, _smartflo.WrongNumberDispositions, _smartflo.InvalidNumberDispositions, _smartflo.NumberWorksDispositions);

            string id = referenceId.Trim();

            if (meaning == DispositionMeaning.NumberWorks)
            {
                // The agent spoke to the candidate, so the number is right after all (a flag raised by a mis-click, or a
                // number SIDH has since corrected). Every active flag on them is cleared, with the call as the note.
                List<NumberFlag> active = await _db.NumberFlags
                    .Where(f => f.ClearedDate == null && f.ReferenceId == id)
                    .ToListAsync(cancellationToken);
                if (active.Count == 0)
                {
                    return NumberFlagChange.None;
                }

                DateTime now = DateTime.UtcNow;
                foreach (NumberFlag flag in active)
                {
                    flag.ClearedDate = now;
                    flag.ClearedBy = null;
                    flag.ClearedNote = Clip($"A later call (campaign {campaignId}) was marked \"{disposition?.Trim()}\".", 200);
                }

                await _db.SaveChangesAsync(cancellationToken);
                foreach (NumberFlag flag in active)
                {
                    await _audit.LogAsync(null, "ClearNumberFlag", EntityName, flag.NumberFlagId.ToString(CultureInfo.InvariantCulture),
                        CancellationToken.None, $"answered call; campaign {campaignId}");
                }

                return NumberFlagChange.Cleared;
            }

            string? reason = DispositionRules.ReasonFor(meaning);
            if (reason is null)
            {
                return NumberFlagChange.None;
            }

            // A wrong number is wrong for every channel: an SMS or WhatsApp to it would reach the same stranger.
            const string channel = SuppressionChannel.All;

            bool exists = await _db.NumberFlags.AsNoTracking()
                .AnyAsync(f => f.ClearedDate == null && f.ReferenceId == id && f.Channel == channel, cancellationToken);
            if (exists)
            {
                return NumberFlagChange.AlreadyFlagged;
            }

            var row = new NumberFlag
            {
                ReferenceId = id,
                Reason = reason,
                Channel = channel,
                Source = NumberFlagSource.DialerDisposition,
                Detail = Clip(disposition, 100),
                CampaignId = campaignId,
                CallId = Clip(callId, 100),
                Agent = Clip(agent, 50),
                FlaggedDate = DateTime.UtcNow,
            };
            _db.NumberFlags.Add(row);

            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // The same call's events racing: the unique index on active flags lets one win, which is the outcome wanted.
                _logger.LogInformation(ex, "Number flag insert collided; the candidate is already flagged.");
                _db.Entry(row).State = EntityState.Detached;
                return NumberFlagChange.AlreadyFlagged;
            }

            // The audit detail carries the reason and campaign, never the reference ID.
            await _audit.LogAsync(null, "FlagNumber", EntityName, row.NumberFlagId.ToString(CultureInfo.InvariantCulture),
                CancellationToken.None, $"reason {reason}; campaign {campaignId}");

            return NumberFlagChange.Flagged;
        }

        // ------------------------------------------------------------------ staff

        public async Task<ServiceResult<string>> ClearAsync(
            long numberFlagId, ClearNumberFlagRequest request, int userId, CancellationToken cancellationToken = default)
        {
            string? note = Clip(request?.Note, 200);
            if (note is null || note.Length < 3)
            {
                return ServiceResult<string>.Fail("Say why the flag is being cleared (for example \"SIDH corrected the number\").");
            }

            NumberFlag? row = await _db.NumberFlags.FirstOrDefaultAsync(f => f.NumberFlagId == numberFlagId, cancellationToken);
            if (row is null)
            {
                return ServiceResult<string>.Fail("That flag was not found.", StatusCodes.Status404NotFound);
            }

            if (row.ClearedDate is not null)
            {
                return ServiceResult<string>.Ok("Already cleared.", "Already cleared.");
            }

            row.ClearedDate = DateTime.UtcNow;
            row.ClearedBy = userId;
            row.ClearedNote = note;
            await _db.SaveChangesAsync(cancellationToken);

            await _audit.LogAsync(userId, "ClearNumberFlag", EntityName, row.NumberFlagId.ToString(CultureInfo.InvariantCulture),
                CancellationToken.None, $"reason {row.Reason}");

            return ServiceResult<string>.Ok("Cleared.", "Flag cleared. The candidate will be included in campaigns again.");
        }

        public async Task<ServiceResult<PagedResult<NumberFlagResponse>>> ListAsync(
            NumberFlagQueryParameters query, CancellationToken cancellationToken = default)
        {
            ServiceResult<List<NumberFlagResponse>> all = await LoadAsync(query, cancellationToken);
            if (!all.Success || all.Data is null)
            {
                return ServiceResult<PagedResult<NumberFlagResponse>>.Fail(all.Message ?? "Could not list the flags.", all.StatusCode);
            }

            List<NumberFlagResponse> items = all.Data
                .Skip((query.Page - 1) * query.PageSize)
                .Take(query.PageSize)
                .ToList();

            return ServiceResult<PagedResult<NumberFlagResponse>>.Ok(
                new PagedResult<NumberFlagResponse>(items, query.Page, query.PageSize, all.Data.Count), all.Message);
        }

        public async Task<ServiceResult<ExportPlan>> PlanExportAsync(NumberFlagQueryParameters query, CancellationToken cancellationToken = default)
        {
            ServiceResult<List<NumberFlagResponse>> all = await LoadAsync(query, cancellationToken);
            if (!all.Success || all.Data is null)
            {
                return ServiceResult<ExportPlan>.Fail(all.Message ?? "Could not export the flags.", all.StatusCode);
            }

            var columns = new List<ExcelColumn>
            {
                new("Reference ID", 24), new("State", 24), new("Reason", 18), new("Found on (IST)", 24), new("Campaign", 34), new("Evidence", 34),
            };
            if (query.IncludeCleared)
            {
                columns.AddRange(new ExcelColumn[] { new("Status", 14), new("Cleared on (IST)", 24), new("Why it was cleared", 44) });
            }

            var filters = new List<(string, string)>();
            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                filters.Add(("Reference ID contains", query.Search.Trim()));
            }

            if (query.StateId is int stateId)
            {
                filters.Add(("State", await _db.States.AsNoTracking().Where(s => s.StateId == stateId).Select(s => s.StateName)
                    .FirstOrDefaultAsync(cancellationToken) ?? stateId.ToString(CultureInfo.InvariantCulture)));
            }

            if (NumberFlagReason.Values.FirstOrDefault(v => string.Equals(v, query.Reason?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } reason)
            {
                filters.Add(("Reason", NumberFlagReason.Label(reason)));
            }

            if (query.IncludeCleared)
            {
                filters.Add(("Cleared flags", "Included"));
            }

            return ServiceResult<ExportPlan>.Ok(new ExportPlan
            {
                Title = "Numbers to fix",
                SheetName = "Numbers to fix",
                FileName = "numbers-to-fix",
                Columns = columns,
                Filters = filters,
                Note = all.Message == StatesUnavailable ? StatesUnavailable : null,
                RowCount = all.Data.Count,
                ReadSlices = _ => Slices(all.Data, query.IncludeCleared),
            });

            static async IAsyncEnumerable<IReadOnlyList<object?[]>> Slices(List<NumberFlagResponse> flags, bool withCleared)
            {
                await Task.CompletedTask;
                foreach (NumberFlagResponse[] slice in flags.Chunk(5000))
                {
                    yield return slice.Select(f => Row(f, withCleared)).ToList();
                }
            }
        }

        private static object?[] Row(NumberFlagResponse f, bool withCleared)
        {
            var row = new List<object?>
            {
                f.ReferenceId,
                f.State ?? (f.InSidh ? null : "(no longer in SIDH)"),
                new ExcelStatus(f.ReasonLabel, f.ClearedDate is null ? ExcelTone.Bad : ExcelTone.Neutral),
                f.FlaggedDate,
                f.CampaignName ?? (f.CampaignId is int id ? $"Campaign {id}" : null),
                f.Detail,
            };
            if (withCleared)
            {
                row.Add(f.ClearedDate is null ? new ExcelStatus("To fix", ExcelTone.Warning) : new ExcelStatus("Cleared", ExcelTone.Good));
                row.Add(f.ClearedDate);
                row.Add(f.ClearedNote);
            }

            return row.ToArray();
        }

        // ------------------------------------------------------------------ helpers

        private async Task<ServiceResult<List<NumberFlagResponse>>> LoadAsync(NumberFlagQueryParameters query, CancellationToken cancellationToken)
        {
            IQueryable<NumberFlag> q = _db.NumberFlags.AsNoTracking();

            if (!query.IncludeCleared)
            {
                q = q.Where(f => f.ClearedDate == null);
            }

            if (NumberFlagReason.Values.FirstOrDefault(v => string.Equals(v, query.Reason?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } reason)
            {
                q = q.Where(f => f.Reason == reason);
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                string term = query.Search.Trim();
                q = q.Where(f => f.ReferenceId.Contains(term));
            }

            var rows = await q
                .OrderByDescending(f => f.FlaggedDate)
                .Select(f => new
                {
                    Flag = f,
                    CampaignName = _db.Campaigns.Where(c => c.CampaignId == f.CampaignId).Select(c => c.CampaignName).FirstOrDefault(),
                })
                .ToListAsync(cancellationToken);

            // The state is SIDH's current one (it is what the Client corrects against), looked up live, never stored.
            // When SIDH cannot be reached the flags are still listed, without states; only a state filter needs SIDH.
            Dictionary<string, SidhCandidate>? candidates = null;
            try
            {
                IReadOnlyList<SidhCandidate> all = await _sidh.GetCandidatesAsync(cancellationToken);
                candidates = all
                    .GroupBy(c => c.ReferenceId, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "SIDH candidate fetch failed while listing number flags; listing them without states.");
                if (query.StateId is not null)
                {
                    return ServiceResult<List<NumberFlagResponse>>.Fail(
                        "Could not reach SIDH to look up the candidates' states, so the list cannot be filtered by state. Try again, or clear the state filter.",
                        StatusCodes.Status502BadGateway);
                }
            }

            var list = new List<NumberFlagResponse>(rows.Count);
            foreach (var r in rows)
            {
                SidhCandidate? candidate = null;
                candidates?.TryGetValue(r.Flag.ReferenceId, out candidate);
                if (query.StateId is int stateId && candidate?.StateId != stateId)
                {
                    continue;
                }

                list.Add(new NumberFlagResponse
                {
                    NumberFlagId = r.Flag.NumberFlagId,
                    ReferenceId = r.Flag.ReferenceId,
                    State = candidate?.State,
                    StateId = candidate?.StateId,
                    // Unknown (shown as in SIDH) when SIDH could not be reached.
                    InSidh = candidates is null || candidate is not null,
                    Reason = r.Flag.Reason,
                    ReasonLabel = NumberFlagReason.Label(r.Flag.Reason),
                    Channel = r.Flag.Channel,
                    Source = r.Flag.Source,
                    Detail = r.Flag.Detail,
                    CampaignId = r.Flag.CampaignId,
                    CampaignName = r.CampaignName,
                    Agent = r.Flag.Agent,
                    FlaggedDate = r.Flag.FlaggedDate,
                    ClearedDate = r.Flag.ClearedDate,
                    ClearedByStaff = r.Flag.ClearedBy is not null,
                    ClearedNote = r.Flag.ClearedNote,
                });
            }

            return candidates is null
                ? ServiceResult<List<NumberFlagResponse>>.Ok(list, StatesUnavailable)
                : ServiceResult<List<NumberFlagResponse>>.Ok(list);
        }

        private static string? Clip(string? value, int max)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string trimmed = value.Trim();
            return trimmed.Length > max ? trimmed[..max] : trimmed;
        }
    }
}
