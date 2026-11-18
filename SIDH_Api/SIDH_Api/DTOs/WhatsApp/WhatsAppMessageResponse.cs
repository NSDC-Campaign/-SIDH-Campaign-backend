namespace SIDH_Api.DTOs.WhatsApp
{
    /// <summary>Projection of a WhatsApp log row — never exposes the EF entity.</summary>
    public class WhatsAppMessageResponse
    {
        public long WhatsAppLogId { get; set; }

        public int CampaignId { get; set; }

        public string? CampaignName { get; set; }

        public string ReferenceId { get; set; } = string.Empty;

        public string? MessageId { get; set; }

        public string? TemplateName { get; set; }

        public string? DeliveryStatus { get; set; }

        public DateTime? SentDate { get; set; }

        public DateTime? DeliveredDate { get; set; }

        public DateTime? ReadDate { get; set; }

        public string? ErrorMessage { get; set; }
    }
}
