namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>One reason on the campaign's Skipped chart.</summary>
    public sealed class CampaignSkipReasonCount
    {
        public string Reason { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int Count { get; set; }
    }

    /// <summary>How many candidates the campaign skipped, by reason. Only those still not reached.</summary>
    public sealed class CampaignSkipSummary
    {
        public int Total { get; set; }
        public List<CampaignSkipReasonCount> Reasons { get; set; } = new();
    }

    /// <summary>One skipped candidate: reference ID and state only, never a name or a number.</summary>
    public sealed class CampaignSkipRow
    {
        public string ReferenceId { get; set; } = string.Empty;
        public string? State { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string ReasonLabel { get; set; } = string.Empty;
        public string? Detail { get; set; }
        public string Channel { get; set; } = string.Empty;
        public DateTime SkippedAt { get; set; }
    }

    public sealed class CampaignSkipQueryParameters
    {
        /// <summary>A SkipReason value; empty for every reason.</summary>
        public string? Reason { get; set; }

        /// <summary>Part of a reference ID.</summary>
        public string? Search { get; set; }

        public int Page { get; set; } = 1;

        public int PageSize { get; set; } = 25;
    }
}
