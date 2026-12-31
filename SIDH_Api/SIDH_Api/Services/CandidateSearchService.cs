using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Candidates;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Services
{
    /// <inheritdoc cref="ICandidateSearchService"/>
    /// <remarks>
    /// Built for lakhs of people on a small database. The list walks an index in reference ID order and stops after one
    /// page; only the total has to read everything that matches, so it is a request of its own.
    /// </remarks>
    public sealed class CandidateSearchService : ICandidateSearchService
    {
        public const int MaxPageSize = 100;
        public const int MaxCampaignOptions = 500;

        /// <summary>People looked up at a time while writing a download.</summary>
        private const int ExportSlice = 5000;

        /// <summary>Seconds one query may take: after an idle time the database reads everything from disk.</summary>
        private const int QueryTimeoutSeconds = 60;

        private static readonly TimeSpan IstOffset = TimeSpan.FromMinutes(330);
        private const string StateSpellingsKey = "candidate-search:state-spellings";

        private readonly SidhContext _db;
        private readonly IStateService _states;
        private readonly IMemoryCache _cache;
        private readonly IListExporter _exporter;

        public CandidateSearchService(SidhContext db, IStateService states, IMemoryCache cache, IListExporter exporter)
        {
            _db = db;
            _states = states;
            _cache = cache;
            _exporter = exporter;
        }

        /// <summary>One matching row of a source table. No campaign for people who were not contacted.</summary>
        private sealed class Hit
        {
            public string ReferenceId { get; set; } = string.Empty;
            public string Status { get; set; } = string.Empty;
            public int CampaignId { get; set; }
            public DateTime? When { get; set; }
            public string? Reason { get; set; }
            public string? Detail { get; set; }
            public int? StateId { get; set; }
        }

        public async Task<ServiceResult<CandidatePage>> GetPageAsync(CandidateSearchPageQuery query, CancellationToken cancellationToken = default)
        {
            if (CandidateStatus.Check(query) is { } problem)
            {
                return ServiceResult<CandidatePage>.Fail(problem);
            }

            _db.Database.SetCommandTimeout(QueryTimeoutSeconds);
            int size = Math.Clamp(query.PageSize, 1, MaxPageSize);
            int page = Math.Clamp(query.Page, 1, int.MaxValue / size);
            Filter filter = await ReadFilterAsync(query, cancellationToken);

            // One more than the page, to know whether there is a next one.
            List<string> references = await People(filter)
                .OrderBy(r => r)
                .Skip((page - 1) * size)
                .Take(size + 1)
                .ToListAsync(cancellationToken);
            bool hasNext = references.Count > size;

            return ServiceResult<CandidatePage>.Ok(new CandidatePage
            {
                Items = await LoadRowsAsync(filter, references.Take(size).ToList(), cancellationToken),
                Page = page,
                PageSize = size,
                HasNext = hasNext,
            });
        }

        public async Task<ServiceResult<CandidateCount>> CountAsync(CandidateSearchQuery query, CancellationToken cancellationToken = default)
        {
            if (CandidateStatus.Check(query) is { } problem)
            {
                return ServiceResult<CandidateCount>.Fail(problem);
            }

            _db.Database.SetCommandTimeout(QueryTimeoutSeconds);
            Filter filter = await ReadFilterAsync(query, cancellationToken);
            var count = new CandidateCount { People = await People(filter).CountAsync(cancellationToken) };
            count.Entries = await CountEntriesAsync(filter, count.People, cancellationToken);

            if (filter.Status == CandidateStatus.Skipped)
            {
                var byReason = await Skipped(filter with { Reason = null })
                    .GroupBy(h => h.Reason!)
                    .Select(g => new { Reason = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken);
                count.Reasons = SkipReason.All
                    .Select(r => new CandidateReasonCount
                    {
                        Reason = r,
                        Label = SkipReason.Label(r),
                        Count = byReason.FirstOrDefault(b => b.Reason == r)?.Count ?? 0,
                    })
                    .Where(r => r.Count > 0)
                    .ToList();
            }

            return ServiceResult<CandidateCount>.Ok(count);
        }

        public Task<List<CandidateCampaignOption>> GetCampaignsAsync(CancellationToken cancellationToken = default) =>
            _db.Campaigns.AsNoTracking()
                .OrderByDescending(c => c.CreatedDate)
                .Take(MaxCampaignOptions)
                .Select(c => new CandidateCampaignOption { Id = c.CampaignId, Name = c.CampaignName, Channel = c.Channel })
                .ToListAsync(cancellationToken);

        // ------------------------------------------------------------------ download

        public async Task<ServiceResult<ExportPlan>> PlanExportAsync(CandidateSearchQuery query, CancellationToken cancellationToken = default)
        {
            if (CandidateStatus.Check(query) is { } problem)
            {
                return ServiceResult<ExportPlan>.Fail(problem);
            }

            _db.Database.SetCommandTimeout(QueryTimeoutSeconds);
            Filter filter = await ReadFilterAsync(query, cancellationToken);

            // Counts no further than one past the limit.
            int limit = _exporter.MaxRows + 1;
            int count = filter.Status is CandidateStatus.NotContacted or null
                ? await People(filter).Take(limit).CountAsync(cancellationToken)
                : await Entries(filter).Take(limit).CountAsync(cancellationToken);

            return ServiceResult<ExportPlan>.Ok(new ExportPlan
            {
                Title = "Candidates",
                SheetName = "Candidates",
                FileName = "candidates" + (filter.Status is { } s ? "-" + StatusName(s).ToLowerInvariant().Replace(' ', '-') : string.Empty),
                Columns = new ExcelColumn[]
                {
                    new("Reference ID", 24), new("State", 24), new("Status", 18), new("Campaign", 34), new("Channel", 16),
                    new("Reason", 34), new("Detail", 48), new("Date (IST)", 24),
                },
                Filters = await DescribeAsync(query, cancellationToken),
                RowCount = count,
                ReadSlices = token => ReadSlicesAsync(filter, token),
            });
        }

        private async IAsyncEnumerable<IReadOnlyList<object?[]>> ReadSlicesAsync(
            Filter filter, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            // The search runs once; the reference IDs alone are small. The details follow a slice at a time.
            List<string> people = await People(filter).OrderBy(r => r).Take(_exporter.MaxRows).ToListAsync(cancellationToken);
            foreach (string[] slice in people.Chunk(ExportSlice))
            {
                var rows = new List<object?[]>(slice.Length);
                foreach (CandidateRow row in await LoadRowsAsync(filter, slice.ToList(), cancellationToken))
                {
                    if (row.Entries.Count == 0)
                    {
                        rows.Add(Row(row, null));
                    }

                    rows.AddRange(row.Entries.Select(entry => Row(row, entry)));
                }

                yield return rows;
            }

            static object?[] Row(CandidateRow row, CandidateEntry? entry) => new object?[]
            {
                row.ReferenceId, row.State,
                entry is null ? new ExcelStatus("Not contacted yet", ExcelTone.Neutral) : new ExcelStatus(entry.StatusLabel, entry.Status switch
                {
                    CandidateStatus.Responded => ExcelTone.Good,
                    CandidateStatus.Skipped => ExcelTone.Warning,
                    _ => ExcelTone.Neutral,
                }),
                entry?.Campaign, entry?.Channel, entry?.Reason, entry?.Detail, entry?.When,
            };
        }

        private static string StatusName(string status) => status switch
        {
            CandidateStatus.SmsSent => "SMS sent",
            CandidateStatus.NotResponded => "Not responded",
            CandidateStatus.NotContacted => "Not contacted yet",
            _ => status,
        };

        /// <summary>The filters in words, for the file's second sheet.</summary>
        private async Task<List<(string, string)>> DescribeAsync(CandidateSearchQuery q, CancellationToken cancellationToken)
        {
            var filters = new List<(string, string)>();
            if (q.Status is { } status) filters.Add(("Status", StatusName(status)));
            if (q.Reason is { } reason) filters.Add(("Reason", SkipReason.Label(reason)));
            if (q.StateId is { } stateId)
            {
                IReadOnlyDictionary<string, int> states = await _states.GetStateIdMapAsync(cancellationToken);
                filters.Add(("State", states.FirstOrDefault(s => s.Value == stateId).Key ?? stateId.ToString(CultureInfo.InvariantCulture)));
            }

            if (q.CampaignId is { } campaignId)
            {
                filters.Add(("Campaign", await _db.Campaigns.AsNoTracking().Where(c => c.CampaignId == campaignId).Select(c => c.CampaignName)
                    .FirstOrDefaultAsync(cancellationToken) ?? campaignId.ToString(CultureInfo.InvariantCulture)));
            }

            if (q.From is { } from) filters.Add(("From", from.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)));
            if (q.To is { } to) filters.Add(("To", to.ToString("dd MMM yyyy", CultureInfo.InvariantCulture)));
            if (q.Search is { } search) filters.Add(("Reference ID starts with", search));
            return filters;
        }

        // ------------------------------------------------------------------ the filters as queries

        /// <summary>The checked filters, with the days as UTC times and the state as NSDC spells it.</summary>
        private sealed record Filter(
            string? Status, string? Reason, int? StateId, StateSpellings? State, int? CampaignId, DateTime? From, DateTime? Before, string? Search);

        /// <summary>
        /// How the NSDC rows write one state, and which values mean "no state" (the training centre's state then counts).
        /// </summary>
        private sealed record StateSpellings(List<string> Names, List<string> Blanks);

        private async Task<Filter> ReadFilterAsync(CandidateSearchQuery q, CancellationToken cancellationToken) => new(
            q.Status, q.Reason, q.StateId,
            q.StateId is { } id && q.Status != CandidateStatus.Skipped ? await SpellingsOfAsync(id, cancellationToken) : null,
            q.CampaignId, IndianMidnight(q.From), IndianMidnight(q.To?.AddDays(1)), q.Search);

        /// <summary>Different reference IDs that match.</summary>
        private IQueryable<string> People(Filter f) => f.Status switch
        {
            CandidateStatus.NotContacted => NotContacted(f).Select(c => c.CandidateId).Distinct(),
            // Looking someone up: anyone we know, whether or not a campaign has reached them.
            null => Entries(f).Select(h => h.ReferenceId).Union(Candidates(f).Select(c => c.CandidateId)),
            _ => Entries(f).Select(h => h.ReferenceId).Distinct(),
        };

        private IQueryable<Hit> Entries(Filter f) => f.Status switch
        {
            CandidateStatus.Skipped => Skipped(f),
            CandidateStatus.SmsSent => Contacted(f, smsOnly: true),
            CandidateStatus.Responded => Responded(f),
            CandidateStatus.NotResponded => NotResponded(f),
            null => Contacted(f, smsOnly: false).Concat(Responded(f)).Concat(Skipped(f)),
            _ => throw new InvalidOperationException($"'{f.Status}' has no entries."),
        };

        private async Task<int> CountEntriesAsync(Filter f, int people, CancellationToken cancellationToken) =>
            f.Status is CandidateStatus.NotContacted ? people : await Entries(f).CountAsync(cancellationToken);

        private IQueryable<Hit> Skipped(Filter f)
        {
            IQueryable<CampaignSkip> rows = CampaignSkipService.StillSkipped(_db);
            if (f.CampaignId is { } campaignId) rows = rows.Where(s => s.CampaignId == campaignId);
            if (f.StateId is { } stateId) rows = rows.Where(s => s.StateId == stateId);
            if (f.Reason is { } reason) rows = rows.Where(s => s.Reason == reason);
            if (f.From is { } from) rows = rows.Where(s => s.SkippedAt >= from);
            if (f.Before is { } before) rows = rows.Where(s => s.SkippedAt < before);
            if (f.Search is { } start) rows = rows.Where(s => s.ReferenceId.StartsWith(start));

            return rows.Select(s => new Hit
            {
                ReferenceId = s.ReferenceId, Status = CandidateStatus.Skipped, CampaignId = s.CampaignId, When = s.SkippedAt,
                Reason = s.Reason, Detail = s.Detail, StateId = s.StateId,
            });
        }

        private IQueryable<CampaignRecipient> Sent(Filter f)
        {
            IQueryable<CampaignRecipient> rows = _db.CampaignRecipients.AsNoTracking().Where(r => r.SentDate != null);
            if (f.CampaignId is { } campaignId) rows = rows.Where(r => r.CampaignId == campaignId);
            if (f.From is { } from) rows = rows.Where(r => r.SentDate >= from);
            if (f.Before is { } before) rows = rows.Where(r => r.SentDate < before);
            if (f.Search is { } start) rows = rows.Where(r => r.ReferenceId.StartsWith(start));
            if (f.State is { } state)
            {
                IQueryable<NsdcCandidate> inState = InState(_db.NsdcCandidates.AsNoTracking(), state);
                rows = rows.Where(r => inState.Any(c => c.CandidateId == r.ReferenceId));
            }

            return rows;
        }

        private IQueryable<Hit> Contacted(Filter f, bool smsOnly)
        {
            IQueryable<CampaignRecipient> rows = Sent(f);
            if (smsOnly)
            {
                rows = rows.Where(r => _db.Campaigns.Any(c => c.CampaignId == r.CampaignId && c.Channel == CampaignChannel.Sms));
            }

            return rows.Select(r => new Hit
            {
                ReferenceId = r.ReferenceId, Status = CandidateStatus.SmsSent, CampaignId = r.CampaignId, When = r.SentDate,
                Reason = null, Detail = null, StateId = null,
            });
        }

        /// <summary>Completed forms, as everywhere else: not the ones that ended early (wrong person, training not confirmed).</summary>
        private IQueryable<FormResponse> Completed() =>
            _db.FormResponses.AsNoTracking().Where(a => a.Disposition == null || a.Disposition == ResponseDisposition.Completed);

        private IQueryable<Hit> Responded(Filter f)
        {
            IQueryable<FormResponse> rows = Completed()
                .Where(a => _db.CampaignRecipients.Any(r => r.CampaignId == a.CampaignId && r.ReferenceId == a.ReferenceId));
            if (f.CampaignId is { } campaignId) rows = rows.Where(a => a.CampaignId == campaignId);
            if (f.From is { } from) rows = rows.Where(a => a.SubmittedDate >= from);
            if (f.Before is { } before) rows = rows.Where(a => a.SubmittedDate < before);
            if (f.Search is { } start) rows = rows.Where(a => a.ReferenceId.StartsWith(start));
            if (f.State is { } state)
            {
                IQueryable<NsdcCandidate> inState = InState(_db.NsdcCandidates.AsNoTracking(), state);
                rows = rows.Where(a => inState.Any(c => c.CandidateId == a.ReferenceId));
            }

            return rows.Select(a => new Hit
            {
                ReferenceId = a.ReferenceId, Status = CandidateStatus.Responded, CampaignId = a.CampaignId, When = a.SubmittedDate,
                Reason = null, Detail = null, StateId = null,
            });
        }

        /// <summary>Contacted, and no completed form: in the chosen campaign, or in any when none is chosen.</summary>
        private IQueryable<Hit> NotResponded(Filter f)
        {
            IQueryable<FormResponse> answers = Completed();
            if (f.CampaignId is { } campaignId) answers = answers.Where(a => a.CampaignId == campaignId);

            return Sent(f)
                .Where(r => !answers.Any(a => a.ReferenceId == r.ReferenceId))
                .Select(r => new Hit
                {
                    ReferenceId = r.ReferenceId, Status = CandidateStatus.NotResponded, CampaignId = r.CampaignId, When = r.SentDate,
                    Reason = null, Detail = null, StateId = null,
                });
        }

        /// <summary>People NSDC still returns, narrowed by state and reference ID.</summary>
        private IQueryable<NsdcCandidate> Candidates(Filter f)
        {
            IQueryable<NsdcCandidate> rows = _db.NsdcCandidates.AsNoTracking().Where(c => !c.IsMissing);
            if (f.State is { } state) rows = InState(rows, state);
            if (f.Search is { } start) rows = rows.Where(c => c.CandidateId.StartsWith(start));
            return rows;
        }

        private IQueryable<NsdcCandidate> NotContacted(Filter f)
        {
            IQueryable<CampaignRecipient> reached = _db.CampaignRecipients.AsNoTracking().Where(r => r.SentDate != null || r.FormSubmitted);
            if (f.CampaignId is { } campaignId) reached = reached.Where(r => r.CampaignId == campaignId);
            return Candidates(f).Where(c => !reached.Any(r => r.ReferenceId == c.CandidateId));
        }

        private static IQueryable<NsdcCandidate> InState(IQueryable<NsdcCandidate> rows, StateSpellings state)
        {
            List<string> names = state.Names;
            List<string> blanks = state.Blanks;
            return rows.Where(c => names.Contains(c.CanState!)
                || ((c.CanState == null || blanks.Contains(c.CanState)) && names.Contains(c.TcState!)));
        }

        // ------------------------------------------------------------------ rows

        /// <summary>The rows of these people, in the order given: their matching entries and their state.</summary>
        private async Task<List<CandidateRow>> LoadRowsAsync(Filter f, List<string> references, CancellationToken cancellationToken)
        {
            if (references.Count == 0)
            {
                return new List<CandidateRow>();
            }

            // EF.Parameter sends the whole list as one parameter, however long it is.
            List<Hit> hits = f.Status == CandidateStatus.NotContacted
                ? new List<Hit>()
                : await Entries(f).Where(h => EF.Parameter(references).Contains(h.ReferenceId)).ToListAsync(cancellationToken);
            ILookup<string, Hit> byPerson = hits.ToLookup(h => h.ReferenceId, StringComparer.OrdinalIgnoreCase);

            List<int> campaignIds = hits.Select(h => h.CampaignId).Distinct().ToList();
            var campaigns = (await _db.Campaigns.AsNoTracking()
                    .Where(c => campaignIds.Contains(c.CampaignId))
                    .Select(c => new { c.CampaignId, c.CampaignName, c.Channel })
                    .ToListAsync(cancellationToken))
                .ToDictionary(c => c.CampaignId);

            IReadOnlyDictionary<string, int> stateIds = await _states.GetStateIdMapAsync(cancellationToken);
            Dictionary<string, (string Name, int Id)> stateIndex = CandidateValues.StateIndex(stateIds);
            Dictionary<int, string> stateNames = stateIds.ToDictionary(s => s.Value, s => s.Key);
            var states = (await _db.NsdcCandidates.AsNoTracking()
                    .Where(c => EF.Parameter(references).Contains(c.CandidateId))
                    .Select(c => new { c.CandidateId, c.Id, c.IsMissing, c.CanState, c.TcState })
                    .ToListAsync(cancellationToken))
                .GroupBy(c => c.CandidateId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.OrderBy(c => c.IsMissing).ThenByDescending(c => c.Id)
                        .Select(c => CandidateValues.Clean(c.CanState) ?? CandidateValues.Clean(c.TcState))
                        .FirstOrDefault(s => s is not null),
                    StringComparer.OrdinalIgnoreCase);

            return references.Select(reference =>
            {
                List<Hit> own = byPerson[reference].OrderByDescending(h => h.When).ThenByDescending(h => h.CampaignId).ToList();
                string? raw = states.GetValueOrDefault(reference);
                string? skipState = own.FirstOrDefault(h => h.StateId is not null)?.StateId is { } id ? stateNames.GetValueOrDefault(id) : null;
                return new CandidateRow
                {
                    ReferenceId = reference,
                    // With a state filter on skips, the state stored with the skip is the one that matched.
                    State = f.StateId is not null && skipState is not null
                        ? skipState
                        : CandidateValues.MatchState(stateIndex, raw)?.Name ?? raw ?? skipState,
                    Entries = own.Select(h =>
                    {
                        var campaign = campaigns.GetValueOrDefault(h.CampaignId);
                        return new CandidateEntry
                        {
                            Status = h.Status,
                            StatusLabel = h.Status switch
                            {
                                CandidateStatus.Skipped => "Skipped",
                                CandidateStatus.Responded => "Responded",
                                CandidateStatus.NotResponded => "Not responded",
                                _ => CandidateStatus.ContactLabel(campaign?.Channel),
                            },
                            CampaignId = h.CampaignId,
                            Campaign = campaign?.CampaignName ?? $"Campaign {h.CampaignId}",
                            Channel = campaign?.Channel ?? string.Empty,
                            Reason = h.Reason is null ? null : SkipReason.Label(h.Reason),
                            Detail = h.Detail,
                            When = h.When is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : null,
                        };
                    }).ToList(),
                };
            }).ToList();
        }

        /// <summary>
        /// The spellings of a state in the NSDC rows ("ORISSA", "Odisha"), found from the values really there, so the
        /// database can compare plain text. The list of values is kept for an hour.
        /// </summary>
        private async Task<StateSpellings> SpellingsOfAsync(int stateId, CancellationToken cancellationToken)
        {
            List<string> values = (await _cache.GetOrCreateAsync(StateSpellingsKey, async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
                return await _db.NsdcCandidates.AsNoTracking()
                    .Where(c => c.CanState != null)
                    .Select(c => c.CanState!)
                    .Distinct()
                    .ToListAsync(cancellationToken);
            }))!;

            IReadOnlyDictionary<string, int> stateIds = await _states.GetStateIdMapAsync(cancellationToken);
            Dictionary<string, (string Name, int Id)> index = CandidateValues.StateIndex(stateIds);
            List<string> names = values.Where(v => CandidateValues.MatchState(index, v)?.Id == stateId)
                .Concat(stateIds.Where(s => s.Value == stateId).Select(s => s.Key))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return new StateSpellings(names, values.Where(v => CandidateValues.Clean(v) is null).ToList());
        }

        /// <summary>Midnight in India at the start of a day, as UTC.</summary>
        private static DateTime? IndianMidnight(DateOnly? day) =>
            day is { } d ? DateTime.SpecifyKind(d.ToDateTime(TimeOnly.MinValue) - IstOffset, DateTimeKind.Utc) : null;
    }
}
