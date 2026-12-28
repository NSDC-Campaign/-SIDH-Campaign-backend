using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.FormResponses;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Read/reporting endpoints for stored form submissions. Shares the "api/forms"
    /// prefix with <see cref="FormsController"/> but owns the response-browsing routes.
    /// </summary>
    [ApiController]
    [Route("api/forms")]
    [Authorize]
    public class FormResponsesController : ControllerBase
    {
        private readonly IFormResponseService _responses;
        private readonly IAuditService _audit;

        public FormResponsesController(IFormResponseService responses, IAuditService audit)
        {
            _responses = responses;
            _audit = audit;
        }

        /// <summary>Distinct fields + values for a form — powers dynamic columns and filters.</summary>
        [HttpGet("{formId:int}/response-schema")]
        public async Task<IActionResult> GetSchema(int formId, [FromQuery] int? campaignId, CancellationToken cancellationToken)
        {
            return ToActionResult(await _responses.GetSchemaAsync(formId, campaignId, cancellationToken));
        }

        /// <summary>Paged, filtered responses for a form (filters are per-field, AND-combined).</summary>
        [HttpPost("{formId:int}/responses")]
        public async Task<IActionResult> Query(int formId, [FromBody] FormResponseQueryRequest request, CancellationToken cancellationToken)
        {
            FormResponseQueryRequest query = request ?? new FormResponseQueryRequest();
            var result = await _responses.QueryAsync(formId, query, cancellationToken);

            // This page shows what candidates submitted, so who looked is recorded: how many rows,
            // never the search text or filter values (see ReadAudit).
            if (result.Success && result.Data is { } page)
            {
                await ReadAudit.RecordAsync(_audit, User, ReadAudit.ViewFormResponses, "Form", formId,
                    ReadAudit.Describe(page.Page, page.Items.Count, page.TotalCount,
                        query.Filters?.Count ?? 0, !string.IsNullOrWhiteSpace(query.Search)));
            }

            return ToActionResult(result);
        }

        /// <summary>Completion dashboard: sent vs submitted counts + per-field breakdown for the filters.</summary>
        [HttpPost("{formId:int}/response-stats")]
        public async Task<IActionResult> Stats(int formId, [FromBody] FormResponseQueryRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _responses.GetStatsAsync(formId, request ?? new FormResponseQueryRequest(), cancellationToken));
        }

        /// <summary>The different answers to one question, for "See all" on a question the candidate types.</summary>
        [HttpPost("{formId:int}/response-answers")]
        public async Task<IActionResult> Answers(int formId, [FromBody] FormAnswersRequest request, CancellationToken cancellationToken)
        {
            FormAnswersRequest query = request ?? new FormAnswersRequest();
            var result = await _responses.GetAnswersAsync(formId, query, cancellationToken);

            // These are the candidates' own words, so looking at them is recorded like the responses list.
            if (result.Success && result.Data is { } page)
            {
                await ReadAudit.RecordAsync(_audit, User, ReadAudit.ViewFormAnswers, "Form", formId,
                    ReadAudit.Describe(page.Page, page.Items.Count, page.TotalCount, query.Filters?.Count ?? 0,
                        !string.IsNullOrWhiteSpace(query.Search) || !string.IsNullOrWhiteSpace(query.Find)));
            }

            return ToActionResult(result);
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
