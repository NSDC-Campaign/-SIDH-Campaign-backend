using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.SmsTemplates;
using SIDH_Api.Entities;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Manages the two-table SMS template model (SMSTemplateMaster +
    /// SMSTemplateLanguage) and registers templates with the active SMS provider
    /// (MSG91 addTemplate) so each can send through its own DLT flow. Returns DTOs only.
    /// </summary>
    public class SmsTemplateService : ISmsTemplateService
    {
        private readonly SidhContext _db;
        private readonly ISmsProviderResolver _providerResolver;
        private readonly IAuditService _audit;
        private readonly ILogger<SmsTemplateService> _logger;

        public SmsTemplateService(
            SidhContext db,
            ISmsProviderResolver providerResolver,
            IAuditService audit,
            ILogger<SmsTemplateService> logger)
        {
            _db = db;
            _providerResolver = providerResolver;
            _audit = audit;
            _logger = logger;
        }

        public async Task<ServiceResult<IReadOnlyList<SmsTemplateResponse>>> GetTemplatesAsync(CancellationToken cancellationToken = default)
        {
            List<SmsTemplateResponse> templates = await _db.SmsTemplateMasters.AsNoTracking()
                .OrderByDescending(t => t.TemplateId)
                .Select(t => new SmsTemplateResponse
                {
                    TemplateId = t.TemplateId,
                    TemplateName = t.TemplateName,
                    IsActive = t.IsActive,
                    CreatedDate = t.CreatedDate,
                    Msg91TemplateId = t.Msg91TemplateId,
                    DltTemplateId = t.DltTemplateId,
                    SenderId = t.SenderId,
                    Msg91Status = t.Msg91Status,
                    Languages = t.SmsTemplateLanguages
                        .OrderBy(l => l.Language)
                        .Select(l => new SmsTemplateLanguageDto
                        {
                            TemplateLanguageId = l.TemplateLanguageId,
                            TemplateId = l.TemplateId,
                            Language = l.Language,
                            TemplateContent = l.TemplateContent,
                            IsActive = l.IsActive,
                            ProviderTemplateName = l.ProviderTemplateName,
                            DltTemplateId = l.DltTemplateId,
                        })
                        .ToList(),
                })
                .ToListAsync(cancellationToken);

            return ServiceResult<IReadOnlyList<SmsTemplateResponse>>.Ok(templates);
        }

        public async Task<ServiceResult<SmsTemplateResponse>> GetTemplateAsync(int templateId, CancellationToken cancellationToken = default)
        {
            SmsTemplateResponse? template = await ProjectOne(templateId).FirstOrDefaultAsync(cancellationToken);
            return template is null
                ? ServiceResult<SmsTemplateResponse>.Fail("Template not found.", StatusCodes.Status404NotFound)
                : ServiceResult<SmsTemplateResponse>.Ok(template);
        }

        public async Task<ServiceResult<SmsTemplateResponse>> CreateAsync(CreateSmsTemplateRequest request, int userId, CancellationToken cancellationToken = default)
        {
            var master = new SmsTemplateMaster
            {
                TemplateName = request.TemplateName.Trim(),
                IsActive = true,
                CreatedDate = DateTime.UtcNow,
                CreatedBy = userId > 0 ? userId : null,
            };

            _db.SmsTemplateMasters.Add(master);
            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "CreateSmsTemplate", nameof(SmsTemplateMaster), master.TemplateId.ToString(), cancellationToken);

            return ServiceResult<SmsTemplateResponse>.Ok((await ProjectOne(master.TemplateId).FirstAsync(cancellationToken)), "Template created.");
        }

        public async Task<ServiceResult<SmsTemplateResponse>> UpdateAsync(int templateId, UpdateSmsTemplateRequest request, int userId, CancellationToken cancellationToken = default)
        {
            SmsTemplateMaster? master = await _db.SmsTemplateMasters.FirstOrDefaultAsync(t => t.TemplateId == templateId, cancellationToken);
            if (master is null)
            {
                return ServiceResult<SmsTemplateResponse>.Fail("Template not found.", StatusCodes.Status404NotFound);
            }

            master.TemplateName = request.TemplateName.Trim();
            master.IsActive = request.IsActive;
            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "UpdateSmsTemplate", nameof(SmsTemplateMaster), templateId.ToString(), cancellationToken);

            return ServiceResult<SmsTemplateResponse>.Ok((await ProjectOne(templateId).FirstAsync(cancellationToken)), "Template updated.");
        }

        public async Task<ServiceResult<string>> DeleteAsync(int templateId, int userId, CancellationToken cancellationToken = default)
        {
            SmsTemplateMaster? master = await _db.SmsTemplateMasters.FirstOrDefaultAsync(t => t.TemplateId == templateId, cancellationToken);
            if (master is null)
            {
                return ServiceResult<string>.Fail("Template not found.", StatusCodes.Status404NotFound);
            }

            if (await _db.Campaigns.AnyAsync(
                    c => c.SmsTemplateId == templateId || c.CampaignSmsTemplates.Any(t => t.TemplateId == templateId), cancellationToken))
            {
                return ServiceResult<string>.Fail("This template is used by one or more campaigns and cannot be deleted.", StatusCodes.Status409Conflict);
            }

            _db.SmsTemplateMasters.Remove(master); // language rows cascade
            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "DeleteSmsTemplate", nameof(SmsTemplateMaster), templateId.ToString(), cancellationToken);
            return ServiceResult<string>.Ok("Template deleted.", "Template deleted.");
        }

        public async Task<ServiceResult<SmsTemplateResponse>> RegisterWithProviderAsync(
            int templateId, RegisterSmsTemplateRequest request, int userId, CancellationToken cancellationToken = default)
        {
            SmsTemplateMaster? master = await _db.SmsTemplateMasters.FirstOrDefaultAsync(t => t.TemplateId == templateId, cancellationToken);
            if (master is null)
            {
                return ServiceResult<SmsTemplateResponse>.Fail("Template not found.", StatusCodes.Status404NotFound);
            }

            // Pick the language variant whose content we register (requested, else 'en', else any active).
            string language = string.IsNullOrWhiteSpace(request.Language) ? "en" : request.Language.Trim();
            SmsTemplateLanguage? variant =
                await _db.SmsTemplateLanguages.AsNoTracking()
                    .FirstOrDefaultAsync(l => l.TemplateId == templateId && l.Language == language, cancellationToken)
                ?? await _db.SmsTemplateLanguages.AsNoTracking()
                    .FirstOrDefaultAsync(l => l.TemplateId == templateId && l.IsActive, cancellationToken);

            if (variant is null)
            {
                return ServiceResult<SmsTemplateResponse>.Fail(
                    "Add template content for at least one language before registering it with the provider.",
                    StatusCodes.Status400BadRequest);
            }

            var draft = new SmsProviderTemplateDraft
            {
                Name = master.TemplateName,
                Content = variant.TemplateContent,
                SenderId = string.IsNullOrWhiteSpace(request.SenderId) ? master.SenderId : request.SenderId.Trim(),
                DltTemplateId = string.IsNullOrWhiteSpace(request.DltTemplateId) ? master.DltTemplateId : request.DltTemplateId.Trim(),
            };

            try
            {
                ResolvedSmsProvider resolved = await _providerResolver.ResolveAsync(request.ProviderId, cancellationToken);
                SmsProviderTemplateResult result =
                    await resolved.Provider.CreateTemplateAsync(draft, resolved.Configuration, cancellationToken);

                if (!result.Success)
                {
                    return ServiceResult<SmsTemplateResponse>.Fail(
                        result.ErrorMessage ?? "The provider rejected the template.", StatusCodes.Status502BadGateway);
                }

                master.Msg91TemplateId = result.TemplateId;
                master.Msg91Status = result.Status;
                master.SenderId = draft.SenderId;
                master.DltTemplateId = draft.DltTemplateId;
                await _db.SaveChangesAsync(cancellationToken);

                await _audit.LogAsync(userId, "RegisterSmsTemplate", nameof(SmsTemplateMaster), templateId.ToString(), cancellationToken);

                return ServiceResult<SmsTemplateResponse>.Ok(
                    await ProjectOne(templateId).FirstAsync(cancellationToken),
                    "Template registered with the SMS provider.");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to register SMS template {TemplateId} with the provider.", templateId);
                return ServiceResult<SmsTemplateResponse>.Fail(
                    "Unable to register the template with the SMS provider.", StatusCodes.Status502BadGateway);
            }
        }

        public async Task<ServiceResult<SmsTemplateResponse>> UpsertLanguageAsync(int templateId, UpsertSmsTemplateLanguageRequest request, int userId, CancellationToken cancellationToken = default)
        {
            bool exists = await _db.SmsTemplateMasters.AnyAsync(t => t.TemplateId == templateId, cancellationToken);
            if (!exists)
            {
                return ServiceResult<SmsTemplateResponse>.Fail("Template not found.", StatusCodes.Status404NotFound);
            }

            string language = request.Language.Trim();
            SmsTemplateLanguage? variant = await _db.SmsTemplateLanguages
                .FirstOrDefaultAsync(l => l.TemplateId == templateId && l.Language == language, cancellationToken);

            if (variant is null)
            {
                variant = new SmsTemplateLanguage { TemplateId = templateId, Language = language };
                _db.SmsTemplateLanguages.Add(variant);
            }

            variant.TemplateContent = request.TemplateContent;
            variant.IsActive = request.IsActive;

            // Not sent (an older screen) keeps the stored name; an empty value clears it.
            if (request.ProviderTemplateName is not null)
            {
                string name = request.ProviderTemplateName.Trim();
                variant.ProviderTemplateName = name.Length == 0 ? null : name;
            }

            if (request.DltTemplateId is not null)
            {
                string dltId = request.DltTemplateId.Trim();
                variant.DltTemplateId = dltId.Length == 0 ? null : dltId;
            }

            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "UpsertSmsTemplateLanguage", nameof(SmsTemplateLanguage), variant.TemplateLanguageId.ToString(), cancellationToken);

            return ServiceResult<SmsTemplateResponse>.Ok((await ProjectOne(templateId).FirstAsync(cancellationToken)), "Language saved.");
        }

        public async Task<ServiceResult<string>> DeleteLanguageAsync(int templateLanguageId, int userId, CancellationToken cancellationToken = default)
        {
            SmsTemplateLanguage? variant = await _db.SmsTemplateLanguages.FirstOrDefaultAsync(l => l.TemplateLanguageId == templateLanguageId, cancellationToken);
            if (variant is null)
            {
                return ServiceResult<string>.Fail("Template language not found.", StatusCodes.Status404NotFound);
            }

            _db.SmsTemplateLanguages.Remove(variant);
            await _db.SaveChangesAsync(cancellationToken);
            await _audit.LogAsync(userId, "DeleteSmsTemplateLanguage", nameof(SmsTemplateLanguage), templateLanguageId.ToString(), cancellationToken);
            return ServiceResult<string>.Ok("Language removed.", "Language removed.");
        }

        public async Task<IReadOnlyDictionary<string, string>> GetActiveLanguageMapAsync(int templateId, CancellationToken cancellationToken = default)
        {
            List<SmsTemplateLanguage> rows = await _db.SmsTemplateLanguages.AsNoTracking()
                .Where(l => l.TemplateId == templateId && l.IsActive)
                .ToListAsync(cancellationToken);

            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (SmsTemplateLanguage row in rows)
            {
                map[row.Language] = row.TemplateContent;
            }

            return map;
        }

        private IQueryable<SmsTemplateResponse> ProjectOne(int templateId) =>
            _db.SmsTemplateMasters.AsNoTracking()
                .Where(t => t.TemplateId == templateId)
                .Select(t => new SmsTemplateResponse
                {
                    TemplateId = t.TemplateId,
                    TemplateName = t.TemplateName,
                    IsActive = t.IsActive,
                    CreatedDate = t.CreatedDate,
                    Msg91TemplateId = t.Msg91TemplateId,
                    DltTemplateId = t.DltTemplateId,
                    SenderId = t.SenderId,
                    Msg91Status = t.Msg91Status,
                    Languages = t.SmsTemplateLanguages
                        .OrderBy(l => l.Language)
                        .Select(l => new SmsTemplateLanguageDto
                        {
                            TemplateLanguageId = l.TemplateLanguageId,
                            TemplateId = l.TemplateId,
                            Language = l.Language,
                            TemplateContent = l.TemplateContent,
                            IsActive = l.IsActive,
                            ProviderTemplateName = l.ProviderTemplateName,
                            DltTemplateId = l.DltTemplateId,
                        })
                        .ToList(),
                });
    }
}
