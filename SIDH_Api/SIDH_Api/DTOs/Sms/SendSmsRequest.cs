using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Sms
{
    public class SendSmsRequest
    {
        /// <summary>Campaign this message belongs to (required — every SMS log is campaign-scoped).</summary>
        [Range(1, int.MaxValue, ErrorMessage = "A valid CampaignId is required.")]
        public int CampaignId { get; set; }

        /// <summary>SIDH candidate reference — the number is resolved from SIDH at send time.</summary>
        [Required]
        [StringLength(100, MinimumLength = 1)]
        public string ReferenceId { get; set; } = null!;

        /// <summary>Optional: Tata Tele sends the campaign's approved template, so this text is used only by gateways that take free text.</summary>
        [StringLength(1000)]
        public string Message { get; set; } = string.Empty;

        /// <summary>Optional specific provider id; the active SMS provider is used when omitted.</summary>
        public int? ProviderId { get; set; }
    }
}
