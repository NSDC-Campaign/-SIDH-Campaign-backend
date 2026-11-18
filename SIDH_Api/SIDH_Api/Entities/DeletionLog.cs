using System;

namespace SIDH_Api.Entities;

/// <summary>
/// One row per deletion step. For an erasure the person is identified only by a one-way hash, so the log
/// proves the erasure happened without keeping what was erased.
/// </summary>
public partial class DeletionLog
{
    public long DeletionId { get; set; }

    public DateTime RunDate { get; set; }

    /// <summary>Purge or Erasure.</summary>
    public string Kind { get; set; } = null!;

    public string DataSet { get; set; } = null!;

    /// <summary>Non-personal description of what was selected, e.g. "older than 24 months".</summary>
    public string? Criteria { get; set; }

    public int RowsDeleted { get; set; }

    /// <summary>Rows that would have been deleted but were kept because of a legal hold.</summary>
    public int RowsHeld { get; set; }

    public bool DryRun { get; set; }

    public string? RequestRef { get; set; }

    public string? SubjectHash { get; set; }

    /// <summary>The user who ran it; null for the scheduled job.</summary>
    public int? PerformedBy { get; set; }
}
