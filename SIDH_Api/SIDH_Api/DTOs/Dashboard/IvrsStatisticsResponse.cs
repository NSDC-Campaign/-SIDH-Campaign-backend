namespace SIDH_Api.DTOs.Dashboard
{
    public class IvrsStatisticsResponse
    {
        public long TotalCalls { get; set; }

        public long Completed { get; set; }

        public long Failed { get; set; }

        public long Missed { get; set; }

        /// <summary>Completed calls as a percentage of total (0–100).</summary>
        public double ConnectRate { get; set; }

        public long TotalDurationSeconds { get; set; }

        public double AverageDurationSeconds { get; set; }

        public List<ChartPoint> ByStatus { get; set; } = new();

        /// <summary>Calls initiated per day over the trailing window (zero-filled).</summary>
        public List<ChartPoint> OverTime { get; set; } = new();
    }
}
