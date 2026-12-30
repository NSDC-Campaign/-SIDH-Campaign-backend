namespace SIDH_Api.DTOs.Nsdc
{
    /// <summary>The sync status page. Settings are shown by name and value only where the value is not a secret.</summary>
    public sealed class NsdcSyncStatusDto
    {
        /// <summary>False until the tables are created (Scripts/2026-12-11_NsdcCandidates.sql).</summary>
        public bool TablesExist { get; set; }

        /// <summary>Names of required settings that are not set; empty when the sync can run.</summary>
        public List<string> MissingSettings { get; set; } = new();

        /// <summary>True when the app reads its candidates from the synced table (Sidh:Source = "Nsdc").</summary>
        public bool UsedByApp { get; set; }

        public bool ScheduleEnabled { get; set; }

        /// <summary>The schedule in words, e.g. "1 Jan, Apr, Jul, Oct at 02:00" (Indian time).</summary>
        public string ScheduleText { get; set; } = "";

        public string Schemes { get; set; } = "";

        public bool IncludeMissingCandidates { get; set; }

        /// <summary>The on-screen "Automatic sync" switch (off by default). When off, only a user starts a sync.</summary>
        public bool AutoSyncEnabled { get; set; }

        /// <summary>When automatic sync was turned on (UTC), while it is on.</summary>
        public DateTime? AutoSyncSinceUtc { get; set; }

        /// <summary>When the next scheduled full sync is due (UTC), when the schedule and automatic sync are on.</summary>
        public DateTime? NextScheduledUtc { get; set; }

        /// <summary>Whether the nightly sync of the previous day's certificates is set up (NsdcApi:DailyEnabled).</summary>
        public bool DailyEnabled { get; set; }

        /// <summary>Indian time (HH:mm) of the daily sync.</summary>
        public string DailyAtIst { get; set; } = "";

        /// <summary>When the next daily sync is due (UTC), when it and automatic sync are on.</summary>
        public DateTime? NextDailyUtc { get; set; }

        public int Rows { get; set; }

        /// <summary>Distinct candidate IDs (a candidate in two batches counts once).</summary>
        public int Candidates { get; set; }

        /// <summary>Rows the last complete sync did not return.</summary>
        public int NotSeen { get; set; }

        public List<NsdcSchemeCountDto> PerScheme { get; set; } = new();

        /// <summary>Where the next sync continues, when the last one stopped part-way; null otherwise.</summary>
        public string? ResumeNote { get; set; }

        public List<NsdcSyncRunDto> Runs { get; set; } = new();

        /// <summary>The states that can be synced on their own, spelled as NSDC's state filter expects them.</summary>
        public List<string> StateOptions { get; set; } = new();

        /// <summary>Per state: candidates held, and when the state was last synced (by a full sync or on its own).</summary>
        public List<NsdcStateRowDto> PerState { get; set; } = new();

        /// <summary>NSDC calls made at the same time (NsdcApi:Parallel).</summary>
        public int Parallel { get; set; }

        /// <summary>Today in India: the latest To date "Sync by date" accepts.</summary>
        public DateOnly TodayIst { get; set; }

        /// <summary>
        /// The default From date of "Sync by date": the Indian date the last complete full sync began. Null when no full
        /// sync has finished yet.
        /// </summary>
        public DateOnly? DefaultFromDate { get; set; }

        /// <summary>When the last complete full sync began (UTC); null when none has finished.</summary>
        public DateTime? LastFullSyncStartedUtc { get; set; }

        /// <summary>Longest date range "Sync by date" accepts, in months.</summary>
        public int MaxDateRangeMonths { get; set; }
    }

    /// <summary>One state on the sync page. Counts and dates only.</summary>
    public sealed class NsdcStateRowDto
    {
        /// <summary>The state as NSDC spells it; "" for candidates whose state is blank or unknown.</summary>
        public string State { get; set; } = "";

        public int Rows { get; set; }

        public int Candidates { get; set; }

        public int NotSeen { get; set; }

        /// <summary>When the state was last synced completely (UTC), by a full sync or a sync of this state.</summary>
        public DateTime? LastSyncedAt { get; set; }

        /// <summary>"Full" or "State": how it was last synced.</summary>
        public string? LastSyncedBy { get; set; }

        public int? LastSyncedRunId { get; set; }

        /// <summary>The last sync of this state on its own, when it is newer than the last complete sync.</summary>
        public DateTime? LastAttemptAt { get; set; }

        public string? LastAttemptStatus { get; set; }

        public string? LastAttemptError { get; set; }

        /// <summary>True when the last sync of this state on its own got no records from NSDC (check the spelling).</summary>
        public bool LastAttemptEmpty { get; set; }
    }

    public sealed class NsdcSchemeCountDto
    {
        public string Scheme { get; set; } = "";
        public int Rows { get; set; }
        public int Candidates { get; set; }
        public int NotSeen { get; set; }
    }

    public sealed class NsdcSyncRunDto
    {
        public int Id { get; set; }
        public string Status { get; set; } = "";
        public string Trigger { get; set; } = "";
        public string? Schemes { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime? StartedAt { get; set; }
        public DateTime? FinishedAt { get; set; }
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

        /// <summary>True from "Stop sync" until the running sync has stopped.</summary>
        public bool Stopping { get; set; }

        /// <summary>The states synced, as NSDC spells them; empty for a full sync.</summary>
        public List<string> States { get; set; } = new();

        /// <summary>The certificate issue dates of a "Sync by date" run (inclusive); null for a run not limited by date.</summary>
        public DateOnly? FromDate { get; set; }

        public DateOnly? ToDate { get; set; }

        /// <summary>Parts of the run (one per scheme, or per scheme and state), and how many of them finished.</summary>
        public int Parts { get; set; }

        public int PartsDone { get; set; }

        /// <summary>The earlier run this one continued, when it picked up where that one stopped.</summary>
        public int? ContinuesRunId { get; set; }
    }
}
