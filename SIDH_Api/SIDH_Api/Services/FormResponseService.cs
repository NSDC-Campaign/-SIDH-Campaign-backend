using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.FormResponses;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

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
            IQueryable<FormResponseDetail> details = _db.FormResponseDetails.AsNoTracking()
                .Where(d => d.Response.FormId == formId
                            && d.Response.Disposition == ResponseDisposition.Completed);
            IQueryable<FormResponse> headers = _db.FormResponses.AsNoTracking()
                .Where(r => r.FormId == formId && r.Disposition == ResponseDisposition.Completed);

            if (campaignId is int cid)
            {
                details = details.Where(d => d.Response.CampaignId == cid);
                headers = headers.Where(r => r.CampaignId == cid);
            }

            long total = await headers.LongCountAsync(cancellationToken);

            // Distinct (field, value) pairs, grouped in memory into field → values.
            var pairs = await details
                .Select(d => new { d.FieldName, d.FieldValue })
                .Distinct()
                .ToListAsync(cancellationToken);

            List<FormFieldOptions> fields = pairs
                .GroupBy(p => p.FieldName)
                .Select(g => new FormFieldOptions
                {
                    Field = g.Key,
                    Values = g.Select(x => x.FieldValue)
                        .Where(v => !string.IsNullOrWhiteSpace(v))
                        .Select(v => v!)
                        // A filter has to match the stored answer exactly, so one holding a phone number or email
                        // cannot be offered in its hidden form; it is left out.
                        .Where(v => PiiMasking.HideContacts(v) == v)
                        .Distinct()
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

            var headers = await query
                .OrderByDescending(r => r.SubmittedDate)
                .Skip((request.Page - 1) * request.PageSize)
                .Take(request.PageSize)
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

            List<FormResponseRow> rows = headers.Select(h => new FormResponseRow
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

            var paged = new PagedResult<FormResponseRow>(rows, request.Page, request.PageSize, totalCount);
            return ServiceResult<PagedResult<FormResponseRow>>.Ok(paged);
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

            List<AnswerCount> answers = await CountAnswersAsync(matchingQuery, null, cancellationToken);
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

            List<AnswerCount> answers = await CountAnswersAsync(
                BuildFilteredQuery(formId, request), request.Field.Trim(), cancellationToken);
            return ServiceResult<PagedResult<FieldValueCount>>.Ok(
                AnswerBreakdown.Find(answers, request.Find, request.Page, request.PageSize));
        }

        /// <summary>How often each answer was given, for one question or for all of them.</summary>
        private static async Task<List<AnswerCount>> CountAnswersAsync(
            IQueryable<FormResponse> responses, string? field, CancellationToken cancellationToken)
        {
            IQueryable<FormResponseDetail> details = responses
                .SelectMany(r => r.FormResponseDetails)
                .Where(d => d.FieldValue != null && d.FieldValue != "");
            if (field is not null)
            {
                details = details.Where(d => d.FieldName == field);
            }

            var rows = await details
                .GroupBy(d => new { d.FieldName, d.FieldValue })
                .Select(g => new { g.Key.FieldName, g.Key.FieldValue, Count = g.Count() })
                .ToListAsync(cancellationToken);
            return rows.ConvertAll(x => new AnswerCount(x.FieldName, x.FieldValue!, x.Count));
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
