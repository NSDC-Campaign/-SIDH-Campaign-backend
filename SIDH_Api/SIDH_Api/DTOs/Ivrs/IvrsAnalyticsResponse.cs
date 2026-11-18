namespace SIDH_Api.DTOs.Ivrs
{
    /// <summary>Aggregated IVRS call analytics, chart-ready.</summary>
    public class IvrsAnalyticsResponse
    {
        public long TotalCalls { get; set; }

        public long Completed { get; set; }

        public long Failed { get; set; }

        public long Missed { get; set; }

        /// <summary>Completed calls as a percentage of total (0–100).</summary>
        public double ConnectRate { get; set; }

        public long TotalDurationSeconds { get; set; }

        public double AverageDurationSeconds { get; set; }

        public List<IvrsStatusCount> ByStatus { get; set; } = new();

        /// <summary>Calls initiated per day over the trailing window (zero-filled).</summary>
        public List<IvrsTrendPoint> CallsOverTime { get; set; } = new();
    }

    public class IvrsStatusCount
    {
        public string Status { get; set; } = string.Empty;

        public long Count { get; set; }
    }

    public class IvrsTrendPoint
    {
        public string Date { get; set; } = string.Empty;

        public long Count { get; set; }
    }
}
