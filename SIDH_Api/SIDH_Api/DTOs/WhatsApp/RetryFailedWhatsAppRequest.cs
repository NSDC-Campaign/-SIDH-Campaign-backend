namespace SIDH_Api.DTOs.WhatsApp
{
    /// <summary>Bulk-retry options for failed WhatsApp messages.</summary>
    public class RetryFailedWhatsAppRequest
    {
        /// <summary>Restrict the retry to a single campaign (all campaigns when null).</summary>
        public int? CampaignId { get; set; }

        /// <summary>Safety cap on how many failed messages to reprocess in one call.</summary>
        public int? MaxMessages { get; set; }
    }

    /// <summary>Summary of a bulk retry run.</summary>
    public class RetryFailedWhatsAppResponse
    {
        public int Attempted { get; set; }

        public int Succeeded { get; set; }

        public int Failed { get; set; }
    }
}
