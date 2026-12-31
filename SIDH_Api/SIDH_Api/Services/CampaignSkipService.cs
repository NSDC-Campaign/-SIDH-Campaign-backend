using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Common;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Services
{
    /// <inheritdoc cref="ICampaignSkipService"/>
    public sealed class CampaignSkipService : ICampaignSkipService
    {
        /// <summary>Rows read at a time while an export is written.</summary>
        private const int ExportSlice = 5000;

        /// <summary>Rows looked up and saved in one go.</summary>
        private const int Slice = 1000;

        /// <summary>A repeat of the same reason only moves the date on when the last one is older than this.</summary>
        private static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(1);

        private readonly SidhContext _db;
        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<CampaignSkipService> _logger;

        public CampaignSkipService(SidhContext db, IServiceScopeFactory scopes, ILogger<CampaignSkipService> logger)
        {
            _db = db;
            _scopes = scopes;
            _logger = logger;
        }

        public async Task RecordAsync(
            int campaignId, string channel, IReadOnlyCollection<SkipEntry> skips, CancellationToken cancellationToken = default)
        {
            if (skips.Count == 0)
            {
                return;
            }

            // The last entry for a candidate wins.
            var latest = new Dictionary<string, SkipEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (SkipEntry s in skips)
            {
                string reference = (s.ReferenceId ?? string.Empty).Trim();
                if (reference.Length is > 0 and <= 100 && SkipReason.IsKnown(s.Reason))
                {
                    latest[reference] = s with { ReferenceId = reference, Detail = Clip(s.Detail, 300) };
                }
            }

            try
            {
                // Its own database context, so saving here never saves (or is spoilt by) the caller's pending changes.
                await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
                SidhContext db = scope.ServiceProvider.GetRequiredService<SidhContext>();
                DateTime now = DateTime.UtcNow;
                string channelText = Clip(channel, 30) ?? string.Empty;

                foreach (SkipEntry[] slice in latest.Values.Chunk(Slice))
                {
                    List<string> refs = slice.Select(s => s.ReferenceId).ToList();
                    Dictionary<string, CampaignSkip> existing = (await db.CampaignSkips
                            .Where(s => s.CampaignId == campaignId && refs.Contains(s.ReferenceId))
                            .ToListAsync(cancellationToken))
                        .GroupBy(s => s.ReferenceId, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                    foreach (SkipEntry s in slice)
                    {
                        if (existing.TryGetValue(s.ReferenceId, out CampaignSkip? row))
                        {
                            bool same = row.Reason == s.Reason && row.Detail == s.Detail && row.Channel == channelText;
                            if (same && now - row.SkippedAt < RefreshAfter)
                            {
                                continue; // a dialer "Select all" sees the same people on every call: nothing to write
                            }

                            row.Reason = s.Reason;
                            row.Detail = s.Detail;
                            row.Channel = channelText;
                            row.StateId = s.StateId ?? row.StateId;
                            row.SkippedAt = now;
                        }
                        else
                        {
                            db.CampaignSkips.Add(new CampaignSkip
                            {
                                CampaignId = campaignId,
                                ReferenceId = s.ReferenceId,
                                Channel = channelText,
                                Reason = s.Reason,
                                Detail = s.Detail,
                                StateId = s.StateId,
                                SkippedAt = now,
                            });
                        }
                    }

                    await db.SaveChangesAsync(cancellationToken);
                    db.ChangeTracker.Clear();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Two sends of the same campaign at once, or the table not created yet: the send itself goes on.
                _logger.LogWarning(ex, "Could not record {Count} skipped candidate(s) of campaign {CampaignId}.", latest.Count, campaignId);
            }
        }

        public async Task<ServiceResult<CampaignSkipSummary>> GetSummaryAsync(int campaignId, CancellationToken cancellationToken = default)
        {
            if (!await _db.Campaigns.AsNoTracking().AnyAsync(c => c.CampaignId == campaignId, cancellationToken))
            {
                return ServiceResult<CampaignSkipSummary>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            var counts = await StillSkipped(new[] { campaignId })
                .GroupBy(s => s.Reason)
                .Select(g => new { Reason = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);

            return ServiceResult<CampaignSkipSummary>.Ok(Summary(counts.Select(c => (c.Reason, c.Count))));
        }

        public async Task<ServiceResult<PagedResult<CampaignSkipRow>>> GetPageAsync(
            int campaignId, CampaignSkipQueryParameters query, CancellationToken cancellationToken = default)
        {
            if (!await _db.Campaigns.AsNoTracking().AnyAsync(c => c.CampaignId == campaignId, cancellationToken))
            {
                return ServiceResult<PagedResult<CampaignSkipRow>>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            int page = Math.Max(1, query.Page);
            int pageSize = Math.Clamp(query.PageSize, 1, 200);
            IQueryable<CampaignSkip> rows = Filtered(campaignId, query.Reason, query.Search);

            int total = await rows.CountAsync(cancellationToken);
            List<CampaignSkipRow> items = await ToRows(rows
                    .OrderByDescending(s => s.SkippedAt).ThenBy(s => s.ReferenceId)
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize))
                .ToListAsync(cancellationToken);
            foreach (CampaignSkipRow item in items)
            {
                item.ReasonLabel = SkipReason.Label(item.Reason);
            }

            return ServiceResult<PagedResult<CampaignSkipRow>>.Ok(new PagedResult<CampaignSkipRow>(items, page, pageSize, total));
        }

        public async Task<ServiceResult<ExportPlan>> PlanExportAsync(
            int campaignId, CampaignSkipQueryParameters query, CancellationToken cancellationToken = default)
        {
            string? campaign = await _db.Campaigns.AsNoTracking()
                .Where(c => c.CampaignId == campaignId)
                .Select(c => c.CampaignName)
                .FirstOrDefaultAsync(cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<ExportPlan>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            Dictionary<string, int> byReason = (await Filtered(campaignId, query.Reason, query.Search)
                    .GroupBy(s => s.Reason)
                    .Select(g => new { Reason = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken))
                .ToDictionary(r => r.Reason, r => r.Count, StringComparer.Ordinal);
            List<string> reasons = SkipReason.All.Concat(byReason.Keys.Where(r => !SkipReason.IsKnown(r))).Where(byReason.ContainsKey).ToList();

            var filters = new List<(string, string)> { ("Campaign", campaign) };
            if (SkipReason.All.FirstOrDefault(r => string.Equals(r, query.Reason?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } reason)
            {
                filters.Add(("Reason", SkipReason.Label(reason)));
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                filters.Add(("Reference ID contains", query.Search.Trim()));
            }

            return ServiceResult<ExportPlan>.Ok(new ExportPlan
            {
                Title = "Skipped candidates",
                SheetName = "Skipped candidates",
                FileName = $"campaign-{campaignId}-skipped",
                Columns = new ExcelColumn[]
                {
                    new("Reference ID", 24), new("State", 24), new("Reason", 34), new("Detail", 48), new("Channel", 16), new("Skipped on (IST)", 24),
                },
                Filters = filters,
                RowCount = byReason.Values.Sum(),
                ReadSlices = token => ReadSlicesAsync(campaignId, reasons, query.Search, token),
            });
        }

        /// <summary>Reason by reason, each in reference ID order, continuing after the last ID read (an index covers that).</summary>
        private async IAsyncEnumerable<IReadOnlyList<object?[]>> ReadSlicesAsync(
            int campaignId, List<string> reasons, string? search, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            foreach (string reason in reasons)
            {
                string last = string.Empty;
                List<CampaignSkipRow> rows;
                do
                {
                    string after = last;
                    rows = await ToRows(Filtered(campaignId, null, search)
                            .Where(s => s.Reason == reason && string.Compare(s.ReferenceId, after) > 0)
                            .OrderBy(s => s.ReferenceId)
                            .Take(ExportSlice))
                        .OrderBy(r => r.ReferenceId)
                        .ToListAsync(cancellationToken);
                    if (rows.Count == 0)
                    {
                        break;
                    }

                    yield return rows.ConvertAll(r => new object?[] { r.ReferenceId, r.State, SkipReason.Label(r.Reason), r.Detail, r.Channel, r.SkippedAt });
                    last = rows[^1].ReferenceId;
                }
                while (rows.Count == ExportSlice);
            }
        }

        public async Task<CampaignSkipSummary> CountByReasonAsync(
            IReadOnlyCollection<int> campaignIds, IReadOnlyCollection<int>? stateIds = null, CancellationToken cancellationToken = default)
        {
            var totals = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (int[] slice in campaignIds.Distinct().Chunk(Slice))
            {
                IQueryable<CampaignSkip> q = StillSkipped(slice);
                if (stateIds is { Count: > 0 })
                {
                    List<int> states = stateIds.ToList();
                    q = q.Where(s => s.StateId != null && states.Contains(s.StateId.Value));
                }

                var counts = await q.GroupBy(s => s.Reason)
                    .Select(g => new { Reason = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken);
                foreach (var c in counts)
                {
                    totals[c.Reason] = totals.GetValueOrDefault(c.Reason) + c.Count;
                }
            }

            return Summary(totals.Select(t => (t.Key, t.Value)));
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>Skips of these campaigns whose candidate the campaign has not reached since (no send, no answer).</summary>
        private IQueryable<CampaignSkip> StillSkipped(IReadOnlyCollection<int> campaignIds)
        {
            List<int> ids = campaignIds.ToList();
            return StillSkipped(_db).Where(s => ids.Contains(s.CampaignId));
        }

        /// <summary>The same for every campaign (also used by the Candidates page).</summary>
        internal static IQueryable<CampaignSkip> StillSkipped(SidhContext db) =>
            db.CampaignSkips.AsNoTracking()
                .Where(s => !db.CampaignRecipients.Any(r =>
                    r.CampaignId == s.CampaignId && r.ReferenceId == s.ReferenceId && (r.SentDate != null || r.FormSubmitted)));

        private IQueryable<CampaignSkip> Filtered(int campaignId, string? reason, string? search)
        {
            IQueryable<CampaignSkip> rows = StillSkipped(new[] { campaignId });
            if (SkipReason.All.FirstOrDefault(r => string.Equals(r, reason?.Trim(), StringComparison.OrdinalIgnoreCase)) is { } known)
            {
                rows = rows.Where(s => s.Reason == known);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                string term = search.Trim();
                rows = rows.Where(s => s.ReferenceId.Contains(term));
            }

            return rows;
        }

        private IQueryable<CampaignSkipRow> ToRows(IQueryable<CampaignSkip> rows) =>
            from s in rows
            join st in _db.States.AsNoTracking() on s.StateId equals (int?)st.StateId into states
            from st in states.DefaultIfEmpty()
            select new CampaignSkipRow
            {
                ReferenceId = s.ReferenceId,
                State = st != null ? st.StateName : null,
                Reason = s.Reason,
                Detail = s.Detail,
                Channel = s.Channel,
                SkippedAt = DateTime.SpecifyKind(s.SkippedAt, DateTimeKind.Utc),
            };

        private static CampaignSkipSummary Summary(IEnumerable<(string Reason, int Count)> counts)
        {
            Dictionary<string, int> byReason = counts.ToDictionary(c => c.Reason, c => c.Count, StringComparer.Ordinal);
            var summary = new CampaignSkipSummary();
            foreach (string reason in SkipReason.All.Concat(byReason.Keys.Where(k => !SkipReason.IsKnown(k))))
            {
                int count = byReason.GetValueOrDefault(reason);
                if (count > 0)
                {
                    summary.Reasons.Add(new CampaignSkipReasonCount { Reason = reason, Label = SkipReason.Label(reason), Count = count });
                }
            }

            summary.Total = summary.Reasons.Sum(r => r.Count);
            return summary;
        }

        private static string? Clip(string? value, int max)
        {
            string? v = value?.Trim();
            return string.IsNullOrEmpty(v) ? null : v.Length > max ? v[..max] : v;
        }
    }
}
