using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Common;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <inheritdoc cref="ICampaignSkipService"/>
    public sealed class CampaignSkipService : ICampaignSkipService
    {
        public const int MaxExportRows = 200000;

        /// <summary>Rows looked up and saved in one go.</summary>
        private const int Slice = 1000;

        /// <summary>A repeat of the same reason only moves the date on when the last one is older than this.</summary>
        private static readonly TimeSpan RefreshAfter = TimeSpan.FromHours(1);

        private static readonly TimeSpan IstOffset = TimeSpan.FromMinutes(330);

        private readonly SidhContext _db;
        private readonly IServiceScopeFactory _scopes;
        private readonly IAuditService _audit;
        private readonly ILogger<CampaignSkipService> _logger;

        public CampaignSkipService(SidhContext db, IServiceScopeFactory scopes, IAuditService audit, ILogger<CampaignSkipService> logger)
        {
            _db = db;
            _scopes = scopes;
            _audit = audit;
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

        public async Task<ServiceResult<string>> ExportCsvAsync(
            int campaignId, string? reason, int userId, CancellationToken cancellationToken = default)
        {
            if (!await _db.Campaigns.AsNoTracking().AnyAsync(c => c.CampaignId == campaignId, cancellationToken))
            {
                return ServiceResult<string>.Fail("Campaign not found.", StatusCodes.Status404NotFound);
            }

            List<CampaignSkipRow> rows = await ToRows(Filtered(campaignId, reason, null)
                    .OrderBy(s => s.Reason).ThenBy(s => s.ReferenceId)
                    .Take(MaxExportRows))
                .ToListAsync(cancellationToken);

            var csv = new StringBuilder();
            csv.AppendLine("ReferenceId,State,Reason,Detail,Channel,SkippedOnIst");
            foreach (CampaignSkipRow r in rows)
            {
                csv.Append(Cell(r.ReferenceId)).Append(',')
                    .Append(Cell(r.State)).Append(',')
                    .Append(Cell(SkipReason.Label(r.Reason))).Append(',')
                    .Append(Cell(r.Detail)).Append(',')
                    .Append(Cell(r.Channel)).Append(',')
                    .Append(Cell((r.SkippedAt + IstOffset).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)))
                    .AppendLine();
            }

            // An export takes reference IDs off the platform, so it is recorded (with the count, never the IDs).
            await _audit.LogAsync(userId, "ExportSkippedCandidates", "Campaign", campaignId.ToString(CultureInfo.InvariantCulture),
                CancellationToken.None, $"{rows.Count} row(s)");

            return ServiceResult<string>.Ok(csv.ToString());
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

        private static string Cell(string? value)
        {
            string v = value ?? string.Empty;
            if (v.Length > 0 && "=+-@\t\r".Contains(v[0]))
            {
                v = "'" + v;
            }

            return "\"" + v.Replace("\"", "\"\"") + "\"";
        }

        private static string? Clip(string? value, int max)
        {
            string? v = value?.Trim();
            return string.IsNullOrEmpty(v) ? null : v.Length > max ? v[..max] : v;
        }
    }
}
