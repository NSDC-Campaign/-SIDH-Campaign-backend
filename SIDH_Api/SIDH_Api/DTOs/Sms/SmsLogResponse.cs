namespace SIDH_Api.DTOs.Sms
{
    /// <summary>Projection of an SMS log row — never exposes the EF entity.</summary>
    public class SmsLogResponse
    {
        public long SmsLogId { get; set; }

        public int CampaignId { get; set; }

        public string? CampaignName { get; set; }

        public string ReferenceId { get; set; } = string.Empty;

        public string? MessageId { get; set; }

        public string? DeliveryStatus { get; set; }

        public DateTime? SentDate { get; set; }

        public DateTime? DeliveredDate { get; set; }

        public string? ErrorMessage { get; set; }
    }
}
