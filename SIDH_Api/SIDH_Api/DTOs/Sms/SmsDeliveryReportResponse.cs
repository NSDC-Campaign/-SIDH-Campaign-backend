namespace SIDH_Api.DTOs.Sms
{
    /// <summary>Aggregated delivery outcomes, optionally scoped to a campaign/date range.</summary>
    public class SmsDeliveryReportResponse
    {
        public long TotalSent { get; set; }

        public long Delivered { get; set; }

        public long Pending { get; set; }

        public long Failed { get; set; }

        /// <summary>Delivered as a percentage of total (0–100).</summary>
        public double DeliveryRate { get; set; }

        /// <summary>Failed as a percentage of total (0–100).</summary>
        public double FailureRate { get; set; }

        /// <summary>Full breakdown by raw provider status (chart-ready).</summary>
        public List<SmsStatusCount> ByStatus { get; set; } = new();
    }

    public class SmsStatusCount
    {
        public string Status { get; set; } = string.Empty;

        public long Count { get; set; }
    }
}
