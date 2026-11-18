using System;

namespace SIDH_Api.Entities;

/// <summary>
/// A candidate whose phone number, as SIDH holds it, is known to be wrong: an agent reached someone else or found the
/// number does not exist. While a flag is active the candidate is left out of every campaign on the channels it covers,
/// so nobody else receives their form link. Holds the SIDH reference ID only, never the number. A flag is cleared, not
/// deleted, so the history is kept (Scripts/2026-11-11_DialerCallsAndNumberFlags.sql).
/// </summary>
public partial class NumberFlag
{
    public long NumberFlagId { get; set; }

    public string ReferenceId { get; set; } = null!;

    /// <summary>WrongNumber or InvalidNumber (see <c>NumberFlagReason</c>).</summary>
    public string Reason { get; set; } = null!;

    /// <summary>All, SMS, WhatsApp or Voice: the channels the flag stops (see <c>SuppressionChannel</c>).</summary>
    public string Channel { get; set; } = null!;

    /// <summary>What raised it: DialerDisposition (see <c>NumberFlagSource</c>).</summary>
    public string Source { get; set; } = null!;

    /// <summary>The evidence in a few words, e.g. the disposition the agent chose. Never contact details.</summary>
    public string? Detail { get; set; }

    public int? CampaignId { get; set; }

    public string? CallId { get; set; }

    /// <summary>The dialer's ID for the agent whose disposition raised the flag.</summary>
    public string? Agent { get; set; }

    public DateTime FlaggedDate { get; set; }

    /// <summary>The staff user who cleared it; null when a later call cleared it (the number was answered).</summary>
    public int? ClearedBy { get; set; }

    public DateTime? ClearedDate { get; set; }

    public string? ClearedNote { get; set; }
}
