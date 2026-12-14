namespace SIDH_Api.Entities;

/// <summary>
/// One part of a sync run: one scheme, either every state (State = "") or one state. Holds where the part has got to,
/// so a run that stops part-way is continued by the next run of the same part, and its counts. Never names or numbers.
/// </summary>
public partial class NsdcSyncPart
{
    public int RunId { get; set; }

    public string Scheme { get; set; } = null!;

    /// <summary>The state as NSDC spells it (the API's state filter), or "" for every state.</summary>
    public string State { get; set; } = "";

    /// <summary>Pending, Running, Succeeded or Failed.</summary>
    public string Status { get; set; } = null!;

    /// <summary>The run that began this pass over the part: this run, or an earlier one this run continues.</summary>
    public int CycleRunId { get; set; }

    /// <summary>
    /// When the pass began (database time, UTC). Rows of the part last seen before this were not returned by the pass;
    /// rows seen since were.
    /// </summary>
    public DateTime PassStartedAt { get; set; }

    /// <summary>The first page not yet saved; null once the part is complete.</summary>
    public int? NextPage { get; set; }

    public int PagesFetched { get; set; }

    public int TotalReported { get; set; }

    public int RecordsReceived { get; set; }

    public int Inserted { get; set; }

    public int Updated { get; set; }

    public int Unchanged { get; set; }

    public int Duplicates { get; set; }

    public int Skipped { get; set; }

    public int MarkedMissing { get; set; }

    public int Returned { get; set; }

    public string? Error { get; set; }

    public DateTime? StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }
}
