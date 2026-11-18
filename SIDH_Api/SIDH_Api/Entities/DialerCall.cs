using System;

namespace SIDH_Api.Entities;

/// <summary>
/// One call an agent made from the outbound dialer (Smartflo) for an agent-assisted campaign, as reported by the
/// dialer's webhooks: how the call ended and the disposition the agent chose. Kept apart from the IVRS log, which
/// is for automated calls. Holds the SIDH reference ID only: no name, no phone number and no recording
/// (Scripts/2026-11-11_DialerCallsAndNumberFlags.sql).
/// </summary>
public partial class DialerCall
{
    public long DialerCallId { get; set; }

    public int CampaignId { get; set; }

    public string ReferenceId { get; set; } = null!;

    /// <summary>The dialer's own ID for the call; one row per call.</summary>
    public string CallId { get; set; } = null!;

    /// <summary>The dialer campaign the call was made from, as the dialer reports it.</summary>
    public string? ProviderCampaignId { get; set; }

    /// <summary>Completed, NoAnswer, Busy or Failed (the application's call statuses).</summary>
    public string? CallStatus { get; set; }

    public bool Answered { get; set; }

    public int? DurationSeconds { get; set; }

    /// <summary>The network's hang-up reason as the dialer gives it (a Q.850 code or key).</summary>
    public string? HangupCause { get; set; }

    /// <summary>What the agent selected at the end of the call, e.g. "Wrong Number".</summary>
    public string? Disposition { get; set; }

    public string? SubDisposition { get; set; }

    /// <summary>The dialer's ID for the agent who handled the call (a staff identifier, not the candidate's).</summary>
    public string? Agent { get; set; }

    public DateTime? StartedOn { get; set; }

    public DateTime? EndedOn { get; set; }

    public DateTime CreatedDate { get; set; }

    public DateTime? UpdatedDate { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
