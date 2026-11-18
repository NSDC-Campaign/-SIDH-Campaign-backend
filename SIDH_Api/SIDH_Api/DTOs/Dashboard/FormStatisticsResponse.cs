namespace SIDH_Api.DTOs.Dashboard
{
    public class FormStatisticsResponse
    {
        public int TotalForms { get; set; }

        public int TotalFields { get; set; }

        /// <summary>Distinct submissions (a recipient's set of answers for a campaign).</summary>
        public long TotalResponses { get; set; }

        /// <summary>Raw count of individual field-value rows captured.</summary>
        public long TotalFieldEntries { get; set; }

        /// <summary>Recipients who submitted a form as a percentage of all recipients (0–100).</summary>
        public double SubmissionRate { get; set; }

        /// <summary>Submissions per day over the trailing window (zero-filled).</summary>
        public List<ChartPoint> ResponsesOverTime { get; set; } = new();

        /// <summary>The most frequently answered fields.</summary>
        public List<ChartPoint> TopFields { get; set; } = new();
    }
}
