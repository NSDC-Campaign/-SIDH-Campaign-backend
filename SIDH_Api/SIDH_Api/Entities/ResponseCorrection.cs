using System;

namespace SIDH_Api.Entities;

/// <summary>
/// One answer changed on a submitted response, with the value before and after (Scripts/2026-10-23_ResponseCorrections.sql).
/// Deleted with its response, so the retention purge and erasure remove it without special handling.
/// </summary>
public partial class ResponseCorrection
{
    public long CorrectionId { get; set; }

    public long ResponseId { get; set; }

    public string FieldName { get; set; } = null!;

    /// <summary>The answer before the correction. Null when it was empty.</summary>
    public string? OldValue { get; set; }

    /// <summary>The answer after the correction. Null when it was cleared.</summary>
    public string? NewValue { get; set; }

    public string Reason { get; set; } = null!;

    /// <summary>The Client's request number.</summary>
    public string? RequestReference { get; set; }

    public int? CorrectedBy { get; set; }

    public DateTime CorrectedDate { get; set; }
}
