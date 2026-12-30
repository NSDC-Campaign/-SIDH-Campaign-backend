namespace SIDH_Api.DTOs.SmsTemplates
{
    /// <summary>A template master with all its language variants.</summary>
    public class SmsTemplateResponse
    {
        public int TemplateId { get; set; }

        public string TemplateName { get; set; } = string.Empty;

        public bool IsActive { get; set; }

        public DateTime CreatedDate { get; set; }

        /// <summary>DLT-approved template id supplied at registration.</summary>
        public string? DltTemplateId { get; set; }

        /// <summary>Registered DLT sender / header id.</summary>
        public string? SenderId { get; set; }

        public List<SmsTemplateLanguageDto> Languages { get; set; } = new();
    }

    public class SmsTemplateLanguageDto
    {
        public int TemplateLanguageId { get; set; }

        public int TemplateId { get; set; }

        public string Language { get; set; } = string.Empty;

        public string TemplateContent { get; set; } = string.Empty;

        public bool IsActive { get; set; }

        /// <summary>Name of this language's template in the Tata Tele SMS Template Manager.</summary>
        public string? ProviderTemplateName { get; set; }

        /// <summary>DLT template ID of this language; a campaign can be sent only in a language that has one.</summary>
        public string? DltTemplateId { get; set; }
    }
}
