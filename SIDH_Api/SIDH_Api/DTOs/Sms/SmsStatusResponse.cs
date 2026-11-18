namespace SIDH_Api.DTOs.Sms
{
    public class SmsStatusResponse
    {
        public long SmsLogId { get; set; }

        public string? DeliveryStatus { get; set; }

        public string? MessageId { get; set; }

        public DateTime? SentDate { get; set; }

        public DateTime? DeliveredDate { get; set; }

        public string? ErrorMessage { get; set; }
    }
}
