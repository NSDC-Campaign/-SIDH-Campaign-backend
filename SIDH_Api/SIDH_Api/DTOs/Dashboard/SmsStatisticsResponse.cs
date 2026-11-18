namespace SIDH_Api.DTOs.Dashboard
{
    public class SmsStatisticsResponse
    {
        public long TotalSent { get; set; }

        public long Delivered { get; set; }

        public long Pending { get; set; }

        public long Failed { get; set; }

        /// <summary>Delivered as a percentage of total (0–100).</summary>
        public double DeliveryRate { get; set; }

        /// <summary>Failed as a percentage of total (0–100).</summary>
        public double FailureRate { get; set; }

        public List<ChartPoint> ByStatus { get; set; } = new();

        /// <summary>Messages sent per day over the trailing window (zero-filled).</summary>
        public List<ChartPoint> OverTime { get; set; } = new();
    }
}
