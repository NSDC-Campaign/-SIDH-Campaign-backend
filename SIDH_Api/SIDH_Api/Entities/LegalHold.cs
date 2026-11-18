using System;

namespace SIDH_Api.Entities;

/// <summary>
/// Stops deletion of the records it covers (scheduled purge and erasure) until it is lifted.
/// Covers a whole campaign, one person across all campaigns, or both at once.
/// (Scripts/2026-10-20_RetentionAndLegalHold.sql)
/// </summary>
public partial class LegalHold
{
    public long HoldId { get; set; }

    public int? CampaignId { get; set; }

    public string? ReferenceId { get; set; }

    /// <summary>The Client's reference for the hold (ticket or letter number). Not personal data.</summary>
    public string Reference { get; set; } = null!;

    public string? Note { get; set; }

    public int? CreatedBy { get; set; }

    public DateTime CreatedDate { get; set; }

    public int? LiftedBy { get; set; }

    public DateTime? LiftedDate { get; set; }
}
