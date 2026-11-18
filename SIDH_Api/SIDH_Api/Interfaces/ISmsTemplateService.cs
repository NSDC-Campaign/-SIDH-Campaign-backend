using SIDH_Api.DTOs;
using SIDH_Api.DTOs.SmsTemplates;

namespace SIDH_Api.Interfaces
{
    public interface ISmsTemplateService
    {
        Task<ServiceResult<IReadOnlyList<SmsTemplateResponse>>> GetTemplatesAsync(CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsTemplateResponse>> GetTemplateAsync(int templateId, CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsTemplateResponse>> CreateAsync(CreateSmsTemplateRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsTemplateResponse>> UpdateAsync(int templateId, UpdateSmsTemplateRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> DeleteAsync(int templateId, int userId, CancellationToken cancellationToken = default);

        /// <summary>Registers the template with the active SMS provider (MSG91 addTemplate) and stores the returned id.</summary>
        Task<ServiceResult<SmsTemplateResponse>> RegisterWithProviderAsync(int templateId, RegisterSmsTemplateRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<SmsTemplateResponse>> UpsertLanguageAsync(int templateId, UpsertSmsTemplateLanguageRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> DeleteLanguageAsync(int templateLanguageId, int userId, CancellationToken cancellationToken = default);

        /// <summary>Active language → content map for a template (used during execution).</summary>
        Task<IReadOnlyDictionary<string, string>> GetActiveLanguageMapAsync(int templateId, CancellationToken cancellationToken = default);
    }
}
