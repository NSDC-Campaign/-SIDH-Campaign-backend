using System;

namespace SIDH_Api.Entities;

/// <summary>
/// One person's request not to be contacted, by reference ID (never a name or number), for one
/// channel or for all. Removal is recorded rather than deleted (Scripts/2026-10-19_ContactSuppressions.sql).
/// </summary>
public partial class ContactSuppression
{
    public long SuppressionId { get; set; }

    public string ReferenceId { get; set; } = null!;

    /// <summary>All, SMS, WhatsApp or Voice (see <c>SuppressionChannel</c>).</summary>
    public string Channel { get; set; } = null!;

    /// <summary>CandidateRequest, StaffRecorded, ClientInstruction or Other (see <c>SuppressionReason</c>).</summary>
    public string Reason { get; set; } = null!;

    /// <summary>Short non-personal context. Never contact details.</summary>
    public string? Note { get; set; }

    /// <summary>The staff user who recorded it; null when the person asked through their own form link.</summary>
    public int? CreatedBy { get; set; }

    public DateTime CreatedDate { get; set; }

    public int? RemovedBy { get; set; }

    public DateTime? RemovedDate { get; set; }

    public string? RemovedNote { get; set; }
}
