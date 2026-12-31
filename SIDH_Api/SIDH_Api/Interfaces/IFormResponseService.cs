using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.FormResponses;
using SIDH_Api.Services.Exports;

namespace SIDH_Api.Interfaces
{
    public interface IFormResponseService
    {
        /// <summary>Distinct fields + values for a form's responses (columns + filter options).</summary>
        Task<ServiceResult<FormResponseSchema>> GetSchemaAsync(int formId, int? campaignId, CancellationToken cancellationToken = default);

        /// <summary>Paged responses, pivoted to field→value maps, with dynamic field filters.</summary>
        Task<ServiceResult<PagedResult<FormResponseRow>>> QueryAsync(int formId, FormResponseQueryRequest request, CancellationToken cancellationToken = default);

        /// <summary>Every response the same filters match (paging is ignored), ready to be written as an Excel file.</summary>
        Task<ServiceResult<ExportPlan>> PlanExportAsync(int formId, FormResponseQueryRequest request, CancellationToken cancellationToken = default);

        /// <summary>Completion dashboard: sent vs submitted counts + per-field breakdown for the current filters.</summary>
        Task<ServiceResult<FormResponseStats>> GetStatsAsync(int formId, FormResponseQueryRequest request, CancellationToken cancellationToken = default);

        /// <summary>The different answers to one question, most common first, paged and searchable.</summary>
        Task<ServiceResult<PagedResult<FieldValueCount>>> GetAnswersAsync(int formId, FormAnswersRequest request, CancellationToken cancellationToken = default);
    }
}
