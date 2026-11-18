namespace SIDH_Api.DTOs.Dashboard
{
    /// <summary>A campaign ranked by engagement, with per-channel volume and delivery.</summary>
    public class TopCampaignItem
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public string Channel { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        public DateTime CreatedDate { get; set; }

        public long RecipientCount { get; set; }

        public long SmsCount { get; set; }

        public long WhatsAppCount { get; set; }

        public long IvrsCount { get; set; }

        public long FormResponseCount { get; set; }

        public long DeliveredCount { get; set; }

        /// <summary>Total outbound messages across SMS, WhatsApp and IVRS.</summary>
        public long TotalMessages => SmsCount + WhatsAppCount + IvrsCount;

        /// <summary>Delivered as a percentage of SMS + WhatsApp messages (0–100).</summary>
        public double DeliveryRate =>
            (SmsCount + WhatsAppCount) == 0
                ? 0
                : Math.Round((double)DeliveredCount / (SmsCount + WhatsAppCount) * 100, 1);
    }
}
