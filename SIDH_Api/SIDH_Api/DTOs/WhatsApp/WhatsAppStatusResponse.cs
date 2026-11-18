namespace SIDH_Api.DTOs.WhatsApp
{
    public class WhatsAppStatusResponse
    {
        public long WhatsAppLogId { get; set; }

        public string? DeliveryStatus { get; set; }

        public string? MessageId { get; set; }

        public DateTime? SentDate { get; set; }

        public DateTime? DeliveredDate { get; set; }

        public DateTime? ReadDate { get; set; }

        public string? ErrorMessage { get; set; }
    }
}
