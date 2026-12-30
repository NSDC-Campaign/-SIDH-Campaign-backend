namespace SIDH_Api.Entities;

/// <summary>
/// One run of the NSDC candidate sync, scheduled (quarterly) or started with "Sync now". Holds counts and an
/// error message only, never names or numbers.
/// </summary>
public partial class NsdcSyncRun
{
    public int Id { get; set; }

    /// <summary>Queued, Running, Succeeded, Failed or Stopped. See NsdcSyncStatus.</summary>
    public string Status { get; set; } = null!;

    /// <summary>Schedule or Manual.</summary>
    public string Trigger { get; set; } = null!;

    public int? RequestedByUserId { get; set; }

    /// <summary>The schemes fetched, comma-separated (e.g. "SP,STT").</summary>
    public string? Schemes { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    /// <summary>Updated after every page; a running sync with an old heartbeat has stopped (the app restarted).</summary>
    public DateTime? HeartbeatAt { get; set; }

    public int PagesFetched { get; set; }

    /// <summary>The total the API reported, summed over the schemes.</summary>
    public int TotalReported { get; set; }

    public int RecordsReceived { get; set; }

    public int Inserted { get; set; }

    public int Updated { get; set; }

    public int Unchanged { get; set; }

    /// <summary>The same candidate and batch received twice in one run (the second is ignored).</summary>
    public int Duplicates { get; set; }

    /// <summary>Records without a candidateId (cannot be stored).</summary>
    public int Skipped { get; set; }

    /// <summary>Records not returned this time, now marked "not seen".</summary>
    public int MarkedMissing { get; set; }

    /// <summary>Records that were "not seen" before and came back.</summary>
    public int Returned { get; set; }

    public string? Error { get; set; }

    /// <summary>
    /// The states asked for, as NSDC spells them, separated by "|". Null: a full sync of every state (the scheduled
    /// sync, or "Sync now").
    /// </summary>
    public string? States { get; set; }

    /// <summary>
    /// First certificate issue date asked for ("Sync by date"); null with <see cref="ToDate"/> for a sync not limited by date.
    /// A run limited by date only adds and updates records: it never marks others "not seen".
    /// </summary>
    public DateOnly? FromDate { get; set; }

    /// <summary>Last certificate issue date asked for, inclusive.</summary>
    public DateOnly? ToDate { get; set; }

    /// <summary>
    /// The table's counts (per scheme and per state; no names or numbers) worked out at the end of this run, so the
    /// sync page does not count lakhs of rows when it is opened. Null when they could not be worked out.
    /// </summary>
    public string? CountsJson { get; set; }
}
