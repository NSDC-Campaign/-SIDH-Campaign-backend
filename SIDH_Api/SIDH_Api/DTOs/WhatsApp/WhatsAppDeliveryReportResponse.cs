namespace SIDH_Api.DTOs.WhatsApp
{
    /// <summary>Aggregated delivery outcomes, optionally scoped to a campaign/date range.</summary>
    public class WhatsAppDeliveryReportResponse
    {
        public long TotalSent { get; set; }

        public long Delivered { get; set; }

        public long Read { get; set; }

        public long Pending { get; set; }

        public long Failed { get; set; }

        /// <summary>Delivered (incl. read) as a percentage of total (0–100).</summary>
        public double DeliveryRate { get; set; }

        /// <summary>Read as a percentage of total (0–100).</summary>
        public double ReadRate { get; set; }

        /// <summary>Failed as a percentage of total (0–100).</summary>
        public double FailureRate { get; set; }

        /// <summary>Full breakdown by raw provider status (chart-ready).</summary>
        public List<WhatsAppStatusCount> ByStatus { get; set; } = new();
    }

    public class WhatsAppStatusCount
    {
        public string Status { get; set; } = string.Empty;

        public long Count { get; set; }
    }
}
