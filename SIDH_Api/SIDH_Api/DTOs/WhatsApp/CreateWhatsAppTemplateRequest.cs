using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.WhatsApp
{
    /// <summary>
    /// A new WhatsApp template to submit to the provider for approval. One template
    /// name can carry multiple language variants; each is registered separately with
    /// the provider (WhatsApp templates are per-language).
    /// </summary>
    public class CreateWhatsAppTemplateRequest
    {
        /// <summary>Template name (lowercase letters, numbers and underscores).</summary>
        [Required]
        [StringLength(512, MinimumLength = 1)]
        public string Name { get; set; } = null!;

        /// <summary>WhatsApp category: MARKETING, UTILITY or AUTHENTICATION.</summary>
        [StringLength(30)]
        public string? Category { get; set; }

        /// <summary>One or more language variants to register under this template name.</summary>
        [Required]
        [MinLength(1, ErrorMessage = "At least one language variant is required.")]
        public List<WhatsAppTemplateLanguageInput> Languages { get; set; } = new();

        /// <summary>Optional specific provider id; the active WhatsApp provider is used when omitted.</summary>
        public int? ProviderId { get; set; }
    }

    /// <summary>One language variant of a WhatsApp template.</summary>
    public class WhatsAppTemplateLanguageInput
    {
        /// <summary>Template language code, e.g. "en", "hi", "mr".</summary>
        [Required]
        [StringLength(10, MinimumLength = 2)]
        public string LanguageCode { get; set; } = null!;

        /// <summary>Body text, using {{1}}, {{2}}, … for the dynamic parameters.</summary>
        [Required]
        [StringLength(1024, MinimumLength = 1)]
        public string Body { get; set; } = null!;

        /// <summary>"None" (default), "Text", "Media" or "Location".</summary>
        public string? HeaderType { get; set; }

        /// <summary>Header text (no variables) — required when HeaderType is "Text".</summary>
        [StringLength(60)]
        public string? Header { get; set; }

        /// <summary>"Image", "Video" or "Document" — required when HeaderType is "Media".</summary>
        public string? HeaderMediaFormat { get; set; }

        /// <summary>
        /// Meta media handle for the sample asset (from the Resumable Upload API) —
        /// required when HeaderType is "Media".
        /// </summary>
        public string? HeaderMediaHandle { get; set; }

        /// <summary>Optional footer text.</summary>
        [StringLength(60)]
        public string? Footer { get; set; }

        /// <summary>Sample values for the body placeholders, in order (aids provider review).</summary>
        public List<string>? Example { get; set; }

        /// <summary>
        /// Template buttons, in submission order. Same-type buttons must stay
        /// contiguous (Meta rejects interleaved quick-reply / call-to-action groups);
        /// count limits (10 quick-reply, 1 phone, 2 URL) are validated in the service.
        /// Meta caps templates at 10 button components in total.
        /// </summary>
        [MaxLength(10, ErrorMessage = "A template may have at most 10 buttons.")]
        public List<WhatsAppTemplateButtonInput>? Buttons { get; set; }
    }

    /// <summary>One template button in a create request.</summary>
    public class WhatsAppTemplateButtonInput
    {
        /// <summary>"QuickReply", "PhoneNumber" or "Url".</summary>
        [Required]
        public string Type { get; set; } = null!;

        /// <summary>Button label (max 25 characters, enforced in the service).</summary>
        [Required]
        [StringLength(25, MinimumLength = 1)]
        public string Text { get; set; } = null!;

        /// <summary>Required for a PhoneNumber button.</summary>
        public string? PhoneNumber { get; set; }

        /// <summary>Required for a Url button.</summary>
        public string? Url { get; set; }
    }

    /// <summary>The result of submitting a WhatsApp template (one entry per language).</summary>
    public class WhatsAppTemplateCreateResponse
    {
        public string Name { get; set; } = string.Empty;

        public List<WhatsAppTemplateLanguageResult> Languages { get; set; } = new();
    }

    /// <summary>Per-language outcome of a template submission.</summary>
    public class WhatsAppTemplateLanguageResult
    {
        public string LanguageCode { get; set; } = string.Empty;

        public bool Success { get; set; }

        public string? TemplateId { get; set; }

        /// <summary>Review status, e.g. "PENDING", "APPROVED", "REJECTED".</summary>
        public string? Status { get; set; }

        public string? ErrorMessage { get; set; }
    }
}
