using System.ComponentModel.DataAnnotations;
using SIDH_Api.Helpers;

namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>
    /// Channel-specific payload for a bulk campaign execution. Only the fields
    /// relevant to the campaign's channel are used (Message for SMS; TemplateName /
    /// LanguageCode / Parameters for WhatsApp; none for IVRS). The audience
    /// controls (selection and the two opt-in lists) come from the shared base.
    /// </summary>
    public class ExecuteCampaignRequest : CampaignAudienceRequest
    {
        [StringLength(1000)]
        public string? Message { get; set; }

        [StringLength(100)]
        public string? TemplateName { get; set; }

        [StringLength(10)]
        public string? LanguageCode { get; set; }

        [MaxLength(30, ErrorMessage = "Too many template parameters.")]
        public List<string>? Parameters { get; set; }

        public int? ProviderId { get; set; }
    }
}
