namespace SIDH_Api.Entities;

/// <summary>
/// One background send of a campaign: the operator presses Send once and the server works through the whole audience
/// in batches (see CampaignRunWorker), recording its progress here so the page can show it and so a restart carries on
/// where it stopped. Holds counts and reference IDs only, never names or numbers.
/// </summary>
public partial class CampaignRun
{
    public int CampaignRunId { get; set; }

    public int CampaignId { get; set; }

    public string Channel { get; set; } = null!;

    /// <summary>Running, Paused, Halted (the gateway refused; can be resumed), Completed or Stopped. See CampaignRunStatus.</summary>
    public string Status { get; set; } = null!;

    /// <summary>Candidates the run set out to contact, after the campaign's rules.</summary>
    public int Total { get; set; }

    /// <summary>Accepted by the gateway.</summary>
    public int Sent { get; set; }

    /// <summary>Tried and refused or failed at the gateway (logged, can be retried).</summary>
    public int Failed { get; set; }

    /// <summary>Not tried: no valid number, no template in their language or English, or blocked at send time.</summary>
    public int NotSent { get; set; }

    public int ExcludedAlreadySent { get; set; }

    public int ExcludedPending { get; set; }

    public int ExcludedOptedOut { get; set; }

    public int ExcludedWrongNumber { get; set; }

    public int ExcludedResponded { get; set; }

    /// <summary>
    /// The highest SMS log id when the run began: log rows above it for this campaign were written by this run, so a
    /// resumed run never sends to them again.
    /// </summary>
    public long StartLogId { get; set; }

    /// <summary>
    /// The last reference ID of the last finished batch (candidates are sent in reference ID order). For information
    /// only: a resumed run sends to everyone in the audience it has no SMS log for, wherever they sort.
    /// </summary>
    public string? LastReferenceId { get; set; }

    /// <summary>
    /// The operator's choices (selection, re-included candidates) as JSON, so a resumed run sends to the same people, and
    /// how many SMS files the send takes (see PlannedSmsFiles).
    /// </summary>
    public string RequestJson { get; set; } = null!;

    /// <summary>Why the run halted or was stopped.</summary>
    public string? StoppedReason { get; set; }

    /// <summary>The last error the worker met (it retries); cleared on the next good batch.</summary>
    public string? LastError { get; set; }

    public int StartedBy { get; set; }

    public DateTime CreatedDate { get; set; }

    public DateTime UpdatedDate { get; set; }

    public DateTime? FinishedDate { get; set; }

    /// <summary>Which server instance is working on the run, and until when (so two instances never send the same run).</summary>
    public string? LeaseOwner { get; set; }

    public DateTime? LeaseUntil { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
