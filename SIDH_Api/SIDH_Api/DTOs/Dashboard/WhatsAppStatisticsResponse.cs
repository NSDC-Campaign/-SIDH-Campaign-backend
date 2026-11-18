namespace SIDH_Api.DTOs.Dashboard
{
    public class WhatsAppStatisticsResponse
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

        public List<ChartPoint> ByStatus { get; set; } = new();

        /// <summary>Messages sent per day over the trailing window (zero-filled).</summary>
        public List<ChartPoint> OverTime { get; set; } = new();
    }
}
