using System;

namespace SIDH_Api.Entities;

/// <summary>
/// One consent EVENT for one person: Given or Withdrawn. Never edited (the table has an append-only trigger):
/// a withdrawal is a new row. PrevHash/RowHash chain this person's events so a changed, forged or
/// middle-removed row is detectable. (Scripts/2026-10-21_ConsentRecords.sql)
/// </summary>
public partial class ConsentRecord
{
    public long ConsentId { get; set; }

    public string ReferenceId { get; set; } = null!;

    public int? CampaignId { get; set; }

    public int? FormId { get; set; }

    public long? ResponseId { get; set; }

    /// <summary>Given or Withdrawn.</summary>
    public string Event { get; set; } = null!;

    /// <summary>What the person agreed to, in words. Derived on the server, never taken from the caller.</summary>
    public string Purpose { get; set; } = null!;

    /// <summary>The version of the privacy notice that was shown.</summary>
    public string? NoticeVersion { get; set; }

    /// <summary>FormCheckbox, AgentOnCall, FormLink or Staff.</summary>
    public string Method { get; set; } = null!;

    public string? Channel { get; set; }

    public DateTime RecordedAt { get; set; }

    public string? PrevHash { get; set; }

    public string RowHash { get; set; } = null!;
}
