using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.WhatsApp
{
    public class SendWhatsAppMessageRequest
    {
        /// <summary>Campaign this message belongs to (required — every log is campaign-scoped).</summary>
        [Range(1, int.MaxValue, ErrorMessage = "A valid CampaignId is required.")]
        public int CampaignId { get; set; }

        /// <summary>SIDH candidate reference — the number is resolved from SIDH at send time.</summary>
        [Required]
        [StringLength(100, MinimumLength = 1)]
        public string ReferenceId { get; set; } = null!;

        /// <summary>Name of the approved WhatsApp template to send.</summary>
        [Required]
        [StringLength(100)]
        public string TemplateName { get; set; } = null!;

        /// <summary>Template language code (defaults to "en").</summary>
        [StringLength(10)]
        public string? LanguageCode { get; set; }

        /// <summary>Positional values substituted into the template's {{n}} placeholders.</summary>
        public List<string>? Parameters { get; set; }

        /// <summary>Optional specific provider id; the active WhatsApp provider is used when omitted.</summary>
        public int? ProviderId { get; set; }
    }
}
