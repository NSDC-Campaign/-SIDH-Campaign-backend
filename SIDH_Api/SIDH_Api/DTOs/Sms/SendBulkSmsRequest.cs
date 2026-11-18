using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Sms
{
    /// <summary>Sends one SMS to many candidates resolved from SIDH.</summary>
    public class SendBulkSmsRequest
    {
        [Range(1, int.MaxValue, ErrorMessage = "A valid CampaignId is required.")]
        public int CampaignId { get; set; }

        [Required]
        [StringLength(1000, MinimumLength = 1)]
        public string Message { get; set; } = null!;

        /// <summary>Target SIDH reference ids. Empty/null = every candidate returned by SIDH.</summary>
        public List<string>? ReferenceIds { get; set; }

        public int? ProviderId { get; set; }
    }
}
