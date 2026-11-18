using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Campaigns
{
    public class ScheduleCampaignRequest
    {
        /// <summary>When the campaign should run (UTC).</summary>
        [Required]
        public DateTime ScheduledDate { get; set; }
    }
}
