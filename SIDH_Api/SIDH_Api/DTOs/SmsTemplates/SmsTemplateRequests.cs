using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.SmsTemplates
{
    public class CreateSmsTemplateRequest
    {
        [Required]
        [StringLength(200, MinimumLength = 1)]
        public string TemplateName { get; set; } = null!;
    }

    public class UpdateSmsTemplateRequest
    {
        [Required]
        [StringLength(200, MinimumLength = 1)]
        public string TemplateName { get; set; } = null!;

        public bool IsActive { get; set; } = true;
    }

    /// <summary>Adds or updates one language variant of a template.</summary>
    public class UpsertSmsTemplateLanguageRequest
    {
        [Required]
        [StringLength(20, MinimumLength = 2)]
        public string Language { get; set; } = null!;

        [Required]
        [StringLength(1000, MinimumLength = 1)]
        public string TemplateContent { get; set; } = null!;

        public bool IsActive { get; set; } = true;

        /// <summary>
        /// Name of this language's DLT template in the Tata Tele SMS Template Manager. Left out keeps the stored name; an
        /// empty value clears it. The variables in
        /// <see cref="TemplateContent"/> must be in the same order as in the DLT-approved text.
        /// </summary>
        [StringLength(100)]
        public string? ProviderTemplateName { get; set; }

        /// <summary>
        /// DLT template ID of this language (digits). Left out keeps the stored ID; an empty value clears it. An SMS
        /// campaign can be sent only in a language that has one.
        /// </summary>
        [StringLength(100)]
        [RegularExpression(@"^\s*\d*\s*$", ErrorMessage = "The DLT template ID has digits only.")]
        public string? DltTemplateId { get; set; }
    }
}
