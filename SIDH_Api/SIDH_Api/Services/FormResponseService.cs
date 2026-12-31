using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.FormResponses;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Read-side for stored form submissions. Pivots the EAV FormResponseDetail
    /// rows into per-submission field maps and supports dynamic, per-field filters
    /// so any form's responses can be browsed and filtered (Gender, consent, …).
    /// </summary>
    public class FormResponseService : IFormResponseService
    {
        /// <summary>Values offered per question in the "Add filter" list.</summary>
        private const int MaxDistinctValues = 200;

        /// <summary>Responses read at a time, with all their answers, while an export is written.</summary>
        private const int ExportSlice = 1000;

        /// <summary>Seconds one query of an export may take: after an idle time the database reads everything from disk.</summary>
        private const int ExportTimeoutSeconds = 60;

        private readonly SidhContext _db;
        private readonly IWebHostEnvironment _env;
        private readonly FormStorageSettings _storage;
        private readonly ILogger<FormResponseService> _logger;

        public FormResponseService(
            SidhContext db, IWebHostEnvironment env, IOptions<FormStorageSettings> storage, ILogger<FormResponseService> logger)
        {
            _db = db;
            _env = env;
            _storage = storage.Value;
            _logger = logger;
        }

        public async Task<ServiceResult<FormResponseSchema>> GetSchemaAsync(
            int formId, int? campaignId, CancellationToken cancellationToken = default)
        {
            // The schema describes what candidates ANSWERED, so interactions that closed
            // before the survey was answered are excluded from both the field values and
            // the total they are measured against.
            IQueryable<FormResponse> headers = _db.FormResponses.AsNoTracking()
                .Where(r => r.FormId == formId && r.Disposition == ResponseDisposition.Completed);

            if (campaignId is int cid)
            {
                headers = headers.Where(r => r.CampaignId == cid);
            }

            long total = await headers.LongCountAsync(cancellationToken);

            // The different answers, grouped in memory into field → values. A question nobody answered is kept: it is a
            // column of the list.
            List<AnswerCount> answers = await CountAnswersAsync(headers.SelectMany(r => r.FormResponseDetails), cancellationToken);

            List<FormFieldOptions> fields = answers
                .GroupBy(a => a.Field)
                .Select(g => new FormFieldOptions
                {
                    Field = g.Key,
                    Values = g.Select(a => a.Value)
                        .Where(v => !string.IsNullOrWhiteSpace(v))
                        // A filter has to match the stored answer exactly, so one holding a phone number or email
                        // cannot be offered in its hidden form; it is left out.
                        .Where(v => PiiMasking.HideContacts(v) == v)
                        // The database ignores spaces at the end, so both spellings would find the same responses.
                        .DistinctBy(v => v.TrimEnd(' '))
                        .OrderBy(v => v)
                        .Take(MaxDistinctValues)
                        .ToList(),
                })
                .OrderBy(f => f.Field)
                .ToList();

            return ServiceResult<FormResponseSchema>.Ok(new FormResponseSchema
            {
                FormId = formId,
                TotalResponses = total,
                Fields = fields,
                Choices = FormQuestions.Choices(await ReadFormAsync(formId, cancellationToken)),
            });
        }

        public async Task<ServiceResult<PagedResult<FormResponseRow>>> QueryAsync(
            int formId, FormResponseQueryRequest request, CancellationToken cancellationToken = default)
        {
            IQueryable<FormResponse> query = BuildFilteredQuery(formId, request);

            int totalCount = await query.CountAsync(cancellationToken);

            List<FormResponseRow> rows = await ToRowsAsync(query
                .OrderByDescending(r => r.SubmittedDate)
                .Skip((request.Page - 1) * request.PageSize)
                .Take(request.PageSize), cancellationToken);

            var paged = new PagedResult<FormResponseRow>(rows, request.Page, request.PageSize, totalCount);
            return ServiceResult<PagedResult<FormResponseRow>>.Ok(paged);
        }

        /// <summary>The responses with their answers. Phone numbers and emails typed into an answer are hidden.</summary>
        private async Task<List<FormResponseRow>> ToRowsAsync(IQueryable<FormResponse> responses, CancellationToken cancellationToken)
        {
            var headers = await responses
                .Select(r => new
                {
                    r.ResponseId,
                    r.CampaignId,
                    r.ReferenceId,
                    r.SubmittedDate,
                    r.SubmittedBy,
                    r.Disposition,
                    r.AgentId,
                    r.UserAgent,
                    r.Language,
                    r.StateId,
                    StateName = r.State != null ? r.State.StateName : null,
                })
                .ToListAsync(cancellationToken);

            List<long> ids = headers.Select(h => h.ResponseId).ToList();
            var details = await _db.FormResponseDetails.AsNoTracking()
                .Where(d => ids.Contains(d.ResponseId))
                .Select(d => new { d.ResponseId, d.FieldName, d.FieldValue })
                .ToListAsync(cancellationToken);

            var detailsByResponse = details
                .GroupBy(d => d.ResponseId)
                .ToDictionary(g => g.Key, g => g);

            return headers.Select(h => new FormResponseRow
            {
                ResponseId = h.ResponseId,
                CampaignId = h.CampaignId,
                ReferenceId = h.ReferenceId,
                SubmittedDate = h.SubmittedDate,
                SubmittedBy = string.IsNullOrWhiteSpace(h.SubmittedBy) ? "Candidate" : h.SubmittedBy,
                Disposition = string.IsNullOrWhiteSpace(h.Disposition)
                    ? ResponseDisposition.Completed
                    : h.Disposition,
                AgentId = h.AgentId,
                Device = DeviceGroup.OfSubmission(h.SubmittedBy, h.UserAgent),
                Language = h.Language,
                StateId = h.StateId,
                StateName = h.StateName,
                Values = detailsByResponse.TryGetValue(h.ResponseId, out var d)
                    ? d.GroupBy(x => x.FieldName).ToDictionary(g => g.Key, g => PiiMasking.HideContacts(g.Last().FieldValue))
                    : new Dictionary<string, string?>(),
            }).ToList();
        }

        // ------------------------------------------------------------------ Excel file

        public async Task<ServiceResult<ExportPlan>> PlanExportAsync(
            int formId, FormResponseQueryRequest request, CancellationToken cancellationToken = default)
        {
            var form = await _db.Forms.AsNoTracking()
                .Where(f => f.FormId == formId)
                .Select(f => new { f.FormName, f.Version })
                .FirstOrDefaultAsync(cancellationToken);
            if (form is null)
            {
                return ServiceResult<ExportPlan>.Fail("Form not found.", StatusCodes.Status404NotFound);
            }

            _db.Database.SetCommandTimeout(ExportTimeoutSeconds);
            string? html = await ReadFormAsync(formId, cancellationToken);
            Dictionary<string, Dictionary<string, string>> choices = FormQuestions.Choices(html);

            // Every question that has been answered, in the form's own order; what the form no longer has comes last.
            IReadOnlyList<FormQuestion> questions = FormQuestions.Read(html);
            List<string> order = questions.Select(q => q.Field).ToList();
            var typed = questions.Where(q => q.Typed).Select(q => q.Field).ToHashSet(StringComparer.OrdinalIgnoreCase);
            List<string> stored = await AnsweredFieldsAsync(formId, order, cancellationToken);
            List<string> fields = stored
                .OrderBy(f => order.FindIndex(o => o.Equals(f, StringComparison.OrdinalIgnoreCase)) is var at and >= 0 ? at : int.MaxValue)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var columns = new List<ExcelColumn>
            {
                new("Reference ID", 24), new("Submitted on (IST)", 24), new("Submitted by", 15), new("Agent ID", 14), new("Device", 16),
                new("Outcome", 24), new("State", 24), new("Language", 14), new("Campaign", 34),
            };
            columns.AddRange(fields.Select(f =>
            {
                string heading = FieldWords.Key(f);
                return new ExcelColumn(heading, typed.Contains(f) ? 40 : Math.Clamp(heading.Length + 6, 18, 34));
            }));

            return ServiceResult<ExportPlan>.Ok(new ExportPlan
            {
                Title = "Form responses",
                SheetName = "Responses",
                FileName = "form-responses",
                Columns = columns,
                Filters = await DescribeAsync(form.FormName, form.Version, request, choices, cancellationToken),
                Note = "Phone numbers and emails typed into an answer are hidden.",
                RowCount = await BuildFilteredQuery(formId, request).CountAsync(cancellationToken),
                ReadSlices = token => ReadSlicesAsync(formId, request, fields, choices, token),
            });
        }

        /// <summary>
        /// The questions with an answer to this form. All answers are read once for their different names, without looking
        /// up the form of each (minutes with a crore of answers); only names the form does not have are looked up.
        /// </summary>
        private async Task<List<string>> AnsweredFieldsAsync(int formId, List<string> questions, CancellationToken cancellationToken)
        {
            List<string> names = await _db.FormResponseDetails.AsNoTracking().Select(d => d.FieldName).Distinct().ToListAsync(cancellationToken);
            ILookup<bool, string> known = names.ToLookup(n => questions.Contains(n, StringComparer.OrdinalIgnoreCase));
            List<string> others = known[false].ToList();
            if (others.Count > 0)
            {
                others = await _db.FormResponseDetails.AsNoTracking()
                    .Where(d => others.Contains(d.FieldName) && d.Response.FormId == formId)
                    .Select(d => d.FieldName)
                    .Distinct()
                    .ToListAsync(cancellationToken);
            }

            return known[true].Concat(others).ToList();
        }

        private async IAsyncEnumerable<IReadOnlyList<object?[]>> ReadSlicesAsync(
            int formId, FormResponseQueryRequest request, List<string> fields, Dictionary<string, Dictionary<string, string>> choices,
            [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Dictionary<int, string> campaigns = await _db.Campaigns.AsNoTracking()
                .Where(c => c.FormId == formId || c.FormResponses.Any(r => r.FormId == formId))
                .Select(c => new { c.CampaignId, c.CampaignName })
                .ToDictionaryAsync(c => c.CampaignId, c => c.CampaignName, cancellationToken);

            // The filters run once, for the ids; the answers follow a slice at a time, in the order of the page.
            List<long> ids = await BuildFilteredQuery(formId, request)
                .OrderByDescending(r => r.SubmittedDate).ThenByDescending(r => r.ResponseId)
                .Select(r => r.ResponseId)
                .Take(ExcelWriter.MaxRows)
                .ToListAsync(cancellationToken);

            foreach (long[] slice in ids.Chunk(ExportSlice))
            {
                List<long> wanted = slice.ToList();
                List<FormResponseRow> rows = await ToRowsAsync(_db.FormResponses.AsNoTracking()
                    .Where(r => EF.Parameter(wanted).Contains(r.ResponseId))
                    .OrderByDescending(r => r.SubmittedDate).ThenByDescending(r => r.ResponseId), cancellationToken);
                yield return rows.ConvertAll(r => Row(r, fields, choices, campaigns));
            }
        }

        private static object?[] Row(
            FormResponseRow r, List<string> fields, Dictionary<string, Dictionary<string, string>> choices, Dictionary<int, string> campaigns)
        {
            bool byAgent = r.SubmittedBy == "Agent";
            var row = new object?[9 + fields.Count];
            row[0] = r.ReferenceId;
            row[1] = r.SubmittedDate;
            row[2] = byAgent ? "Agent" : "Candidate";
            row[3] = r.AgentId;
            // On a call the device is the agent's computer, which says nothing about the candidate.
            row[4] = byAgent ? null : r.Device;
            row[5] = new ExcelStatus(OutcomeLabel(r.Disposition), r.Disposition == ResponseDisposition.Completed ? ExcelTone.Good : ExcelTone.Warning);
            row[6] = r.StateName;
            row[7] = SmsTemplateLanguageRule.NameOf(r.Language);
            row[8] = campaigns.GetValueOrDefault(r.CampaignId) ?? $"Campaign {r.CampaignId}";
            for (int i = 0; i < fields.Count; i++)
            {
                row[9 + i] = FieldWords.Cell(r.Values.GetValueOrDefault(fields[i]), fields[i], choices);
            }

            return row;
        }

        /// <summary>"TrainingNotConfirmed" → "Training not confirmed", as on the page.</summary>
        private static string OutcomeLabel(string disposition) => FieldWords.Key(disposition);

        /// <summary>The filters in words, for the file's second sheet.</summary>
        private async Task<List<(string, string)>> DescribeAsync(
            string formName, string? version, FormResponseQueryRequest request,
            Dictionary<string, Dictionary<string, string>> choices, CancellationToken cancellationToken)
        {
            string outcome = request.Disposition?.Trim() ?? string.Empty;
            var filters = new List<(string, string)>
            {
                ("Form", string.IsNullOrWhiteSpace(version) ? formName : $"{formName} ({version})"),
                ("Outcome", outcome.Equals("All", StringComparison.OrdinalIgnoreCase) ? "Any outcome"
                    : OutcomeLabel(ResponseDisposition.Normalize(outcome) ?? (outcome.Length == 0 ? ResponseDisposition.Completed : outcome))),
            };

            if (request.CampaignId is int campaignId)
            {
                filters.Add(("Campaign", await _db.Campaigns.AsNoTracking().Where(c => c.CampaignId == campaignId).Select(c => c.CampaignName)
                    .FirstOrDefaultAsync(cancellationToken) ?? $"Campaign {campaignId}"));
            }

            if (request.StateId is int stateId)
            {
                filters.Add(("State", await _db.States.AsNoTracking().Where(s => s.StateId == stateId).Select(s => s.StateName)
                    .FirstOrDefaultAsync(cancellationToken) ?? $"State {stateId}"));
            }

            if (!string.IsNullOrWhiteSpace(request.SubmittedBy))
            {
                filters.Add(("Submitted by", request.SubmittedBy.Trim()));
            }

            if (request.FromDate is DateTime from)
            {
                filters.Add(("From", from.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)));
            }

            if (request.ToDate is DateTime to)
            {
                filters.Add(("To", to.ToString("dd MMM yyyy, HH:mm", CultureInfo.InvariantCulture)));
            }

            foreach (FormResponseFilter f in request.Filters ?? new List<FormResponseFilter>())
            {
                if (!string.IsNullOrWhiteSpace(f.Field))
                {
                    string field = f.Field.Trim();
                    filters.Add((FieldWords.Key(field), PiiMasking.HideContacts(FieldWords.Answer(f.Value, field, choices)) ?? "(blank)"));
                }
            }

            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                filters.Add(("Search text", PiiMasking.HideContacts(request.Search.Trim())!));
            }

            return filters;
        }

        public async Task<ServiceResult<FormResponseStats>> GetStatsAsync(
            int formId, FormResponseQueryRequest request, CancellationToken cancellationToken = default)
        {
            // Recipients sent this form's link (across the form's campaigns), campaign-scoped.
            IQueryable<CampaignRecipient> sentQuery = _db.CampaignRecipients.AsNoTracking()
                .Where(cr => cr.Campaign.FormId == formId);
            if (request.CampaignId is int scid)
            {
                sentQuery = sentQuery.Where(cr => cr.CampaignId == scid);
            }

            int sent = await sentQuery.CountAsync(cancellationToken);

            // All submissions for the form (campaign/date scoped, before field filters).
            IQueryable<FormResponse> submittedQuery = _db.FormResponses.AsNoTracking()
                .Where(r => r.FormId == formId);
            if (request.CampaignId is int cid)
            {
                submittedQuery = submittedQuery.Where(r => r.CampaignId == cid);
            }

            if (request.FromDate is DateTime from)
            {
                submittedQuery = submittedQuery.Where(r => r.SubmittedDate >= from);
            }

            if (request.ToDate is DateTime to)
            {
                submittedQuery = submittedQuery.Where(r => r.SubmittedDate <= to);
            }

            // "Submitted" is the response count, so it means answered-in-full. Closed
            // interactions are reported alongside it rather than folded into it, so a
            // low completion rate is explained instead of looking like refusals.
            int submitted = await submittedQuery
                .CountAsync(r => r.Disposition == ResponseDisposition.Completed, cancellationToken);

            List<FieldValueCount> closedBreakdown = (await submittedQuery
                .Where(r => r.Disposition != null && r.Disposition != ResponseDisposition.Completed)
                .GroupBy(r => r.Disposition!)
                .Select(g => new { Code = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken))
                .Select(x => new FieldValueCount { Value = x.Code, Count = x.Count })
                .OrderByDescending(x => x.Count)
                .ToList();

            int closed = closedBreakdown.Sum(x => x.Count);

            // Submissions matching the current field filters, plus per-field value distribution.
            IQueryable<FormResponse> matchingQuery = BuildFilteredQuery(formId, request);
            int matching = await matchingQuery.CountAsync(cancellationToken);

            List<AnswerCount> answers = await CountAnswersAsync(Answered(matchingQuery), cancellationToken);
            List<FieldBreakdown> fields = AnswerBreakdown.Build(
                answers, FormQuestions.Read(await ReadFormAsync(formId, cancellationToken)));

            // Device used, for the matching submissions the candidates filled themselves.
            var bySummary = await matchingQuery
                .Where(r => r.SubmittedBy == null || r.SubmittedBy == "Candidate")
                .GroupBy(r => r.UserAgent)
                .Select(g => new { Summary = g.Key, Count = g.Count() })
                .ToListAsync(cancellationToken);
            List<FieldValueCount> submittedByDevice = DeviceGroup.Tally(bySummary.Select(x => (x.Summary, (long)x.Count)))
                .Select(x => new FieldValueCount { Value = x.Group, Count = (int)x.Count })
                .ToList();

            // Link opens for this form's campaigns, by device.
            IQueryable<FormOpen> opens = _db.FormOpens.AsNoTracking().Where(o => o.Campaign.FormId == formId);
            if (request.CampaignId is int ocid)
            {
                opens = opens.Where(o => o.CampaignId == ocid);
            }

            if (request.FromDate is DateTime ofrom)
            {
                opens = opens.Where(o => o.LastOpenedDate >= ofrom);
            }

            if (request.ToDate is DateTime oto)
            {
                opens = opens.Where(o => o.FirstOpenedDate <= oto);
            }

            // Empty until Scripts/2026-12-09_FormOpens.sql has been run (208 = table not found).
            List<(string Group, long Count)> openRows;
            try
            {
                openRows = (await opens
                    .GroupBy(o => o.DeviceGroup)
                    .Select(g => new { Group = g.Key, Count = g.Count() })
                    .ToListAsync(cancellationToken))
                    .Select(x => (x.Group, (long)x.Count))
                    .ToList();
            }
            catch (Microsoft.Data.SqlClient.SqlException ex) when (ex.Number == 208)
            {
                openRows = new();
            }

            List<FieldValueCount> openedByDevice = DeviceGroup.Order(openRows)
                .Select(x => new FieldValueCount { Value = x.Group, Count = (int)x.Count })
                .ToList();

            return ServiceResult<FormResponseStats>.Ok(new FormResponseStats
            {
                FormId = formId,
                Sent = sent,
                Submitted = submitted,
                Closed = closed,
                ClosedByDisposition = closedBreakdown,
                Matching = matching,
                CompletionRate = sent > 0 ? (double)submitted / sent : 0d,
                Fields = fields,
                SubmittedByDevice = submittedByDevice,
                OpenedByDevice = openedByDevice,
            });
        }

        public async Task<ServiceResult<PagedResult<FieldValueCount>>> GetAnswersAsync(
            int formId, FormAnswersRequest request, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(request.Field))
            {
                return ServiceResult<PagedResult<FieldValueCount>>.Fail("Choose a question.", StatusCodes.Status400BadRequest);
            }

            string field = request.Field.Trim();
            List<AnswerCount> answers = await CountAnswersAsync(
                Answered(BuildFilteredQuery(formId, request)).Where(d => d.FieldName == field), cancellationToken);
            return ServiceResult<PagedResult<FieldValueCount>>.Ok(
                AnswerBreakdown.Find(answers, request.Find, request.Page, request.PageSize));
        }

        private static IQueryable<FormResponseDetail> Answered(IQueryable<FormResponse> responses) => responses
            .SelectMany(r => r.FormResponseDetails)
            .Where(d => d.FieldValue != null && d.FieldValue != "");

        /// <summary>
        /// How often each answer was given. The database compares the start of each answer, which is fast (see
        /// <see cref="AnswerGrouping"/>); answers longer than that are read again and counted on their full text.
        /// </summary>
        private static async Task<List<AnswerCount>> CountAnswersAsync(
            IQueryable<FormResponseDetail> details, CancellationToken cancellationToken)
        {
            var rows = await details
                .GroupBy(d => new { d.FieldName, Start = AnswerGrouping.Short(d.FieldValue) })
                .Select(g => new
                {
                    g.Key.FieldName,
                    g.Key.Start,
                    Count = g.Count(),
                    Longer = g.Count(d => EF.Functions.DataLength(d.FieldValue) > AnswerGrouping.ShortBytes),
                })
                .GroupedByHash()
                .ToListAsync(cancellationToken);

            List<AnswerCount> answers = rows
                .Where(x => x.Count > x.Longer)
                .Select(x => new AnswerCount(x.FieldName, x.Start ?? string.Empty, x.Count - x.Longer))
                .ToList();

            List<string> withLonger = rows.Where(x => x.Longer > 0).Select(x => x.FieldName).Distinct().ToList();
            if (withLonger.Count > 0)
            {
                var longer = await details
                    .Where(d => withLonger.Contains(d.FieldName)
                                && EF.Functions.DataLength(d.FieldValue) > AnswerGrouping.ShortBytes)
                    .GroupBy(d => new { d.FieldName, d.FieldValue })
                    .Select(g => new { g.Key.FieldName, g.Key.FieldValue, Count = g.Count() })
                    .ToListAsync(cancellationToken);
                answers.AddRange(longer.Select(x => new AnswerCount(x.FieldName, x.FieldValue!, x.Count)));
            }

            return answers;
        }

        /// <summary>The form's HTML file, or null when it cannot be read.</summary>
        private async Task<string?> ReadFormAsync(int formId, CancellationToken cancellationToken)
        {
            string? file = Path.GetFileName(await _db.Forms.AsNoTracking()
                .Where(f => f.FormId == formId)
                .Select(f => f.HtmlFile)
                .FirstOrDefaultAsync(cancellationToken));
            if (string.IsNullOrWhiteSpace(file))
            {
                return null;
            }

            try
            {
                return await File.ReadAllTextAsync(Path.Combine(FormFiles.DirectoryOf(_env, _storage), file), cancellationToken);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The page still works: questions are listed by name, typed ones are told by their answers, and
                // choices show as stored.
                _logger.LogWarning(ex, "Could not read form template {File} for the responses page.", file);
                return null;
            }
        }

        /// <summary>
        /// Applies the campaign/date/field/search filters shared by the response list
        /// and the stats dashboard. Field filters are AND-combined EXISTS subqueries.
        /// </summary>
        private IQueryable<FormResponse> BuildFilteredQuery(int formId, FormResponseQueryRequest request)
        {
            IQueryable<FormResponse> query = _db.FormResponses.AsNoTracking()
                .Where(r => r.FormId == formId);

            // Completed responses only unless the caller asks otherwise, so this list
            // and the response counts reported elsewhere always agree. "All" opts into
            // seeing interactions that closed early alongside answered surveys.
            string? disposition = request.Disposition?.Trim();
            if (string.IsNullOrEmpty(disposition))
            {
                query = query.Where(r => r.Disposition == ResponseDisposition.Completed);
            }
            else if (!string.Equals(disposition, "All", StringComparison.OrdinalIgnoreCase))
            {
                string code = ResponseDisposition.Normalize(disposition) ?? disposition;
                query = query.Where(r => r.Disposition == code);
            }

            if (request.CampaignId is int cid)
            {
                query = query.Where(r => r.CampaignId == cid);
            }

            if (request.FromDate is DateTime from)
            {
                query = query.Where(r => r.SubmittedDate >= from);
            }

            if (request.ToDate is DateTime to)
            {
                query = query.Where(r => r.SubmittedDate <= to);
            }

            if (request.Filters is { Count: > 0 })
            {
                foreach (FormResponseFilter filter in request.Filters)
                {
                    if (string.IsNullOrWhiteSpace(filter.Field))
                    {
                        continue;
                    }

                    string field = filter.Field.Trim();
                    string? value = filter.Value;
                    query = query.Where(r => r.FormResponseDetails.Any(d => d.FieldName == field && d.FieldValue == value));
                }
            }

            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                string term = request.Search.Trim();
                query = query.Where(r =>
                    r.ReferenceId.Contains(term)
                    || r.FormResponseDetails.Any(d => d.FieldValue != null && d.FieldValue.Contains(term)));
            }

            if (!string.IsNullOrWhiteSpace(request.SubmittedBy))
            {
                string source = request.SubmittedBy.Trim();
                // "OzonetelAgent" was the agent value until 2026-12-09 (see Scripts/2026-12-09_RemoveOzonetelNames.sql).
                if (string.Equals(source, "OzonetelAgent", StringComparison.OrdinalIgnoreCase))
                {
                    source = "Agent";
                }

                // Legacy rows (null) predate the column and are candidate submissions.
                query = string.Equals(source, "Candidate", StringComparison.OrdinalIgnoreCase)
                    ? query.Where(r => r.SubmittedBy == null || r.SubmittedBy == "Candidate")
                    : query.Where(r => r.SubmittedBy == source);
            }

            if (request.StateId is int stateId)
            {
                query = query.Where(r => r.StateId == stateId);
            }

            return query;
        }
    }
}
