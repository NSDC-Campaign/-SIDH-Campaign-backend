using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Ivrs
{
    /// <summary>Registers a caller's request to be called back later.</summary>
    public class CallbackRequestInput
    {
        [Range(1, int.MaxValue, ErrorMessage = "A valid CampaignId is required.")]
        public int CampaignId { get; set; }

        /// <summary>SIDH candidate reference; a tracking reference is generated when omitted.</summary>
        [StringLength(100)]
        public string? ReferenceId { get; set; }
    }
}
