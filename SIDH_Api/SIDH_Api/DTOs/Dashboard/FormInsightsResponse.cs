namespace SIDH_Api.DTOs.Dashboard
{
    /// <summary>
    /// Chart-ready dashboard insights for the Forms-centric platform, optionally
    /// scoped to one state (States.StateId — the unique state key). Response-level
    /// charts filter on the response's captured StateId; campaign-level charts
    /// filter to campaigns that target the state.
    /// </summary>
    public class FormInsightsResponse
    {
        /// <summary>The state this payload is scoped to; null = all states.</summary>
        public int? StateId { get; set; }

        /// <summary>The campaign the response-level charts are scoped to; null = all campaigns.</summary>
        public int? CampaignId { get; set; }

        /// <summary>Daily submissions for the trend window (zero-filled).</summary>
        public List<ChartPoint> SubmissionsOverTime { get; set; } = new();

        /// <summary>Submissions per state (label = state name; ids travel separately).</summary>
        public List<StateChartPoint> ResponsesByState { get; set; } = new();

        /// <summary>Submissions per fill-in language.</summary>
        public List<ChartPoint> ResponsesByLanguage { get; set; } = new();

        /// <summary>Candidate vs Agent submissions.</summary>
        public List<ChartPoint> ResponsesBySource { get; set; } = new();

        /// <summary>
        /// Forms the candidates filled themselves, by the device they used (Android, iPhone / iPad, Keypad phone,
        /// Computer, Unknown). Forms filled in by an agent on a call are left out: that is the agent's computer.
        /// </summary>
        public List<ChartPoint> ResponsesByDevice { get; set; } = new();

        /// <summary>
        /// Candidates who opened their form link, by device, for the campaigns in scope. Counts phones whose browser
        /// could not run the form too, which is why it can be larger than <see cref="ResponsesByDevice"/>.
        /// </summary>
        public List<ChartPoint> OpensByDevice { get; set; } = new();

        /// <summary>
        /// Forms filled per campaign (always across all campaigns — the campaign
        /// filter deliberately does not apply, so the comparison stays meaningful).
        /// </summary>
        public List<CampaignChartPoint> ResponsesByCampaign { get; set; } = new();

        /// <summary>Campaigns (in scope) grouped by status.</summary>
        public List<ChartPoint> CampaignsByStatus { get; set; } = new();

        /// <summary>Per-campaign completion funnel, best-performing first.</summary>
        public List<CampaignCompletionItem> CampaignCompletion { get; set; } = new();

        /// <summary>Recipients reached across campaigns in scope.</summary>
        public long TotalSent { get; set; }

        /// <summary>Of those, how many submitted the form.</summary>
        public long TotalSubmitted { get; set; }

        /// <summary>TotalSubmitted / TotalSent as a 0–100 percentage.</summary>
        public double CompletionRate { get; set; }

        /// <summary>Latest dialer pushes and their outcomes.</summary>
        public List<UploadHealthItem> RecentUploads { get; set; } = new();
    }

    /// <summary>A chart point that also carries the campaign's id, so a click can navigate to it.</summary>
    public class CampaignChartPoint
    {
        public int CampaignId { get; set; }

        public string Label { get; set; } = string.Empty;

        public long Value { get; set; }
    }

    /// <summary>A chart point that also carries the state's id, so a click can drive the filter.</summary>
    public class StateChartPoint
    {
        public int StateId { get; set; }

        public string Label { get; set; } = string.Empty;

        public long Value { get; set; }
    }

    /// <summary>One campaign's reach → submission conversion.</summary>
    public class CampaignCompletionItem
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public long Sent { get; set; }

        public long Submitted { get; set; }

        /// <summary>Submitted / Sent as a 0–100 percentage.</summary>
        public double Rate { get; set; }
    }

    /// <summary>One dialer push and how it fared.</summary>
    public class UploadHealthItem
    {
        public long UploadId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public string DialerCampaignName { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        public int TotalRows { get; set; }

        public int? NumbersProcessed { get; set; }

        public int? NumbersNotProcessed { get; set; }

        public DateTime CreatedDate { get; set; }
    }
}
