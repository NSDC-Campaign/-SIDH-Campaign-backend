namespace SIDH_Api.Entities;

/// <summary>
/// A candidate a campaign meant to contact but did not: why (see Helpers.SkipReason) and when. One row per campaign and
/// candidate; a later skip of the same candidate replaces the reason. Someone the campaign reached afterwards (a sent
/// message, an accepted dialer push, a submitted form) is no longer shown as skipped. Reference ID and state only,
/// never a name or a number.
/// </summary>
public partial class CampaignSkip
{
    public long CampaignSkipId { get; set; }

    public int CampaignId { get; set; }

    public string ReferenceId { get; set; } = null!;

    /// <summary>The channel that skipped them (SMS, or AgentCalling for the dialer).</summary>
    public string Channel { get; set; } = null!;

    /// <summary>A Helpers.SkipReason value.</summary>
    public string Reason { get; set; } = null!;

    /// <summary>More about the reason, such as the gateway's error for a failed send. Never personal data.</summary>
    public string? Detail { get; set; }

    /// <summary>The candidate's state when they were skipped; null when unknown.</summary>
    public int? StateId { get; set; }

    /// <summary>When they were last skipped (UTC).</summary>
    public DateTime SkippedAt { get; set; }
}
