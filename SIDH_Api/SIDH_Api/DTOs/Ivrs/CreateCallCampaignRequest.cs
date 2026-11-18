using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Ivrs
{
    /// <summary>Launches outbound IVRS calls for a batch of recipients under a campaign.</summary>
    public class CreateCallCampaignRequest
    {
        [Range(1, int.MaxValue, ErrorMessage = "A valid CampaignId is required.")]
        public int CampaignId { get; set; }

        [Required]
        [MinLength(1, ErrorMessage = "At least one recipient is required.")]
        public List<CallRecipientInput> Recipients { get; set; } = new();

        /// <summary>Optional specific provider id; the active IVRS provider is used when omitted.</summary>
        public int? ProviderId { get; set; }
    }

    public class CallRecipientInput
    {
        /// <summary>SIDH candidate reference — the number is resolved from SIDH at dial time.</summary>
        [Required]
        [StringLength(100, MinimumLength = 1)]
        public string ReferenceId { get; set; } = null!;
    }
}
