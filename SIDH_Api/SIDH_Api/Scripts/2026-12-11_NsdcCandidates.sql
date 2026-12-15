/*
    2026-12-11_NsdcCandidates.sql
    ------------------------------------------------------------------
    Tables for the NSDC PMKVY Certified Candidates API sync:

      dbo.NsdcCandidates      one row per candidate per batch, copied from the API. The name and phone number are
                              stored ENCRYPTED (key: App Service setting Candidates__EncryptionKey); every other value
                              is kept as the API sent it.
      dbo.NsdcSyncRuns        one row per sync run (the quarterly sync, "Sync now", a sync of selected states, or a
                              sync by certificate date):
                              when, how many records, and any error. Counts only.
      dbo.NsdcSyncParts       one row per scheme and state within a run: where it has got to (so a stopped sync is
                              continued, not started again) and its counts. Counts only.
      dbo.NsdcCandidateStage  a work table the sync fills and empties batch by batch; empty between syncs.

    Adds the tables and their indexes, including a rule that only one sync runs at a time. No existing data changes.
    Safe to run more than once, also on a database where an earlier version of this script was run.
    Run it BEFORE deploying the API version that syncs from NSDC.
*/
SET NOCOUNT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;   -- needed for the filtered index below

IF OBJECT_ID('dbo.NsdcSyncRuns', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.NsdcSyncRuns
    (
        Id                INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_NsdcSyncRuns PRIMARY KEY,
        Status            NVARCHAR(20)   NOT NULL,
        [Trigger]         NVARCHAR(20)   NOT NULL,
        RequestedByUserId INT            NULL,
        Schemes           NVARCHAR(50)   NULL,
        States            NVARCHAR(4000) NULL,
        FromDate          DATE           NULL,
        ToDate            DATE           NULL,
        CountsJson        NVARCHAR(MAX)  NULL,
        CreatedAt         DATETIME2      NOT NULL CONSTRAINT DF_NsdcSyncRuns_CreatedAt DEFAULT (SYSUTCDATETIME()),
        StartedAt         DATETIME2      NULL,
        FinishedAt        DATETIME2      NULL,
        HeartbeatAt       DATETIME2      NULL,
        PagesFetched      INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_PagesFetched DEFAULT (0),
        TotalReported     INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_TotalReported DEFAULT (0),
        RecordsReceived   INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_RecordsReceived DEFAULT (0),
        Inserted          INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_Inserted DEFAULT (0),
        Updated           INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_Updated DEFAULT (0),
        Unchanged         INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_Unchanged DEFAULT (0),
        Duplicates        INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_Duplicates DEFAULT (0),
        Skipped           INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_Skipped DEFAULT (0),
        MarkedMissing     INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_MarkedMissing DEFAULT (0),
        Returned          INT            NOT NULL CONSTRAINT DF_NsdcSyncRuns_Returned DEFAULT (0),
        Error             NVARCHAR(2000) NULL
    );
    PRINT 'Created dbo.NsdcSyncRuns.';
END
ELSE
BEGIN
    PRINT 'dbo.NsdcSyncRuns already exists.';
END

-- The states of a state sync (added 2026-12-14).
IF COL_LENGTH('dbo.NsdcSyncRuns', 'States') IS NULL
BEGIN
    ALTER TABLE dbo.NsdcSyncRuns ADD States NVARCHAR(4000) NULL;
    PRINT 'Added States to dbo.NsdcSyncRuns.';
END

-- The certificate issue dates of a "Sync by date" run (added 2026-12-15). Both null: not limited by date.
IF COL_LENGTH('dbo.NsdcSyncRuns', 'FromDate') IS NULL
BEGIN
    ALTER TABLE dbo.NsdcSyncRuns ADD FromDate DATE NULL, ToDate DATE NULL;
    PRINT 'Added FromDate and ToDate to dbo.NsdcSyncRuns.';
END

-- The table's counts saved at the end of a run, for the sync page (added 2026-12-15). Counts only.
IF COL_LENGTH('dbo.NsdcSyncRuns', 'CountsJson') IS NULL
BEGIN
    ALTER TABLE dbo.NsdcSyncRuns ADD CountsJson NVARCHAR(MAX) NULL;
    PRINT 'Added CountsJson to dbo.NsdcSyncRuns.';
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NsdcSyncRuns_Status' AND object_id = OBJECT_ID('dbo.NsdcSyncRuns'))
BEGIN
    CREATE INDEX IX_NsdcSyncRuns_Status ON dbo.NsdcSyncRuns (Status, CreatedAt);
    PRINT 'Created IX_NsdcSyncRuns_Status.';
END

-- At most one queued and one running sync at a time, even when the API runs on more than one server.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_NsdcSyncRuns_OneOpen' AND object_id = OBJECT_ID('dbo.NsdcSyncRuns'))
BEGIN
    CREATE UNIQUE INDEX UX_NsdcSyncRuns_OneOpen ON dbo.NsdcSyncRuns (Status) WHERE Status IN (N'Queued', N'Running');
    PRINT 'Created UX_NsdcSyncRuns_OneOpen.';
END

IF OBJECT_ID('dbo.NsdcSyncParts', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.NsdcSyncParts
    (
        RunId           INT            NOT NULL,
        Scheme          NVARCHAR(10)   NOT NULL,
        State           NVARCHAR(100)  NOT NULL,   -- '' = every state
        Status          NVARCHAR(20)   NOT NULL,
        CycleRunId      INT            NOT NULL,
        PassStartedAt   DATETIME2      NOT NULL,
        NextPage        INT            NULL,
        PagesFetched    INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_PagesFetched DEFAULT (0),
        TotalReported   INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_TotalReported DEFAULT (0),
        RecordsReceived INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_RecordsReceived DEFAULT (0),
        Inserted        INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_Inserted DEFAULT (0),
        Updated         INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_Updated DEFAULT (0),
        Unchanged       INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_Unchanged DEFAULT (0),
        Duplicates      INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_Duplicates DEFAULT (0),
        Skipped         INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_Skipped DEFAULT (0),
        MarkedMissing   INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_MarkedMissing DEFAULT (0),
        Returned        INT            NOT NULL CONSTRAINT DF_NsdcSyncParts_Returned DEFAULT (0),
        Error           NVARCHAR(1000) NULL,
        StartedAt       DATETIME2      NULL,
        FinishedAt      DATETIME2      NULL,
        CONSTRAINT PK_NsdcSyncParts PRIMARY KEY (RunId, Scheme, State)
    );
    CREATE INDEX IX_NsdcSyncParts_Scheme_State ON dbo.NsdcSyncParts (Scheme, State, RunId);
    PRINT 'Created dbo.NsdcSyncParts.';
END
ELSE
BEGIN
    PRINT 'dbo.NsdcSyncParts already exists.';
END

IF OBJECT_ID('dbo.NsdcCandidates', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.NsdcCandidates
    (
        Id                 BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_NsdcCandidates PRIMARY KEY,
        Scheme             NVARCHAR(10)   NOT NULL,
        CandidateId        NVARCHAR(100)  NOT NULL,
        BatchId            NVARCHAR(100)  NOT NULL,
        SchemeName         NVARCHAR(400)  NULL,
        SubSchemeName      NVARCHAR(400)  NULL,
        TrainingType       NVARCHAR(400)  NULL,
        TcId               NVARCHAR(400)  NULL,
        TcName             NVARCHAR(400)  NULL,
        TpId               NVARCHAR(400)  NULL,
        TpName             NVARCHAR(400)  NULL,
        TcState            NVARCHAR(400)  NULL,
        TcDistrict         NVARCHAR(400)  NULL,
        QpCode             NVARCHAR(400)  NULL,
        SectorName         NVARCHAR(400)  NULL,
        JobRole            NVARCHAR(400)  NULL,
        TrackBatch         NVARCHAR(400)  NULL,
        BatchStartDate     NVARCHAR(50)   NULL,
        BatchEndDate       NVARCHAR(50)   NULL,
        FirstCertifiedDate NVARCHAR(50)   NULL,
        CanState           NVARCHAR(400)  NULL,
        CanStateId         NVARCHAR(50)   NULL,
        Gender             NVARCHAR(50)   NULL,
        NameEncrypted      NVARCHAR(1000) NULL,
        PhoneEncrypted     NVARCHAR(400)  NULL,
        Fingerprint        VARBINARY(32)  NOT NULL,
        FirstSeenAt        DATETIME2      NOT NULL,
        LastSeenAt         DATETIME2      NOT NULL,
        LastChangedAt      DATETIME2      NOT NULL,
        LastSeenRunId      INT            NOT NULL,
        IsMissing          BIT            NOT NULL CONSTRAINT DF_NsdcCandidates_IsMissing DEFAULT (0)
    );
    PRINT 'Created dbo.NsdcCandidates.';
END
ELSE
BEGIN
    PRINT 'dbo.NsdcCandidates already exists.';
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_NsdcCandidates_Candidate_Batch_Scheme' AND object_id = OBJECT_ID('dbo.NsdcCandidates'))
BEGIN
    CREATE UNIQUE INDEX UX_NsdcCandidates_Candidate_Batch_Scheme ON dbo.NsdcCandidates (CandidateId, BatchId, Scheme);
    PRINT 'Created UX_NsdcCandidates_Candidate_Batch_Scheme.';
END

-- For marking "not seen" after a full sync.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NsdcCandidates_Scheme_LastSeen' AND object_id = OBJECT_ID('dbo.NsdcCandidates'))
BEGIN
    CREATE INDEX IX_NsdcCandidates_Scheme_LastSeen ON dbo.NsdcCandidates (Scheme, LastSeenAt) INCLUDE (IsMissing);
    PRINT 'Created IX_NsdcCandidates_Scheme_LastSeen.';
END

-- For marking "not seen" after a state sync, and the counts per state.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NsdcCandidates_Scheme_CanState' AND object_id = OBJECT_ID('dbo.NsdcCandidates'))
BEGIN
    CREATE INDEX IX_NsdcCandidates_Scheme_CanState ON dbo.NsdcCandidates (Scheme, CanState) INCLUDE (LastSeenAt, IsMissing);
    PRINT 'Created IX_NsdcCandidates_Scheme_CanState.';
END

-- Replaced by the two indexes above (an earlier version of this script created it).
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NsdcCandidates_Scheme_LastSeenRun' AND object_id = OBJECT_ID('dbo.NsdcCandidates'))
BEGIN
    DROP INDEX IX_NsdcCandidates_Scheme_LastSeenRun ON dbo.NsdcCandidates;
    PRINT 'Dropped IX_NsdcCandidates_Scheme_LastSeenRun.';
END

-- The work table of an earlier version of this script had another key; it holds nothing between syncs, so it is replaced.
IF OBJECT_ID('dbo.NsdcCandidateStage', 'U') IS NOT NULL AND COL_LENGTH('dbo.NsdcCandidateStage', 'StageKey') IS NULL
BEGIN
    DROP TABLE dbo.NsdcCandidateStage;
    PRINT 'Dropped the earlier dbo.NsdcCandidateStage.';
END

-- Work table of the sync: each batch of records is copied in under its own key, merged into dbo.NsdcCandidates in one
-- statement, and removed again. The name and phone number are already encrypted here. Empty between syncs.
IF OBJECT_ID('dbo.NsdcCandidateStage', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.NsdcCandidateStage
    (
        StageKey           UNIQUEIDENTIFIER NOT NULL,
        Scheme             NVARCHAR(10)   NOT NULL,
        CandidateId        NVARCHAR(100)  NOT NULL,
        BatchId            NVARCHAR(100)  NOT NULL,
        SchemeName         NVARCHAR(400)  NULL,
        SubSchemeName      NVARCHAR(400)  NULL,
        TrainingType       NVARCHAR(400)  NULL,
        TcId               NVARCHAR(400)  NULL,
        TcName             NVARCHAR(400)  NULL,
        TpId               NVARCHAR(400)  NULL,
        TpName             NVARCHAR(400)  NULL,
        TcState            NVARCHAR(400)  NULL,
        TcDistrict         NVARCHAR(400)  NULL,
        QpCode             NVARCHAR(400)  NULL,
        SectorName         NVARCHAR(400)  NULL,
        JobRole            NVARCHAR(400)  NULL,
        TrackBatch         NVARCHAR(400)  NULL,
        BatchStartDate     NVARCHAR(50)   NULL,
        BatchEndDate       NVARCHAR(50)   NULL,
        FirstCertifiedDate NVARCHAR(50)   NULL,
        CanState           NVARCHAR(400)  NULL,
        CanStateId         NVARCHAR(50)   NULL,
        Gender             NVARCHAR(50)   NULL,
        NameEncrypted      NVARCHAR(1000) NULL,
        PhoneEncrypted     NVARCHAR(400)  NULL,
        Fingerprint        VARBINARY(32)  NOT NULL,
        CONSTRAINT PK_NsdcCandidateStage PRIMARY KEY (StageKey, CandidateId, BatchId, Scheme)
    );
    PRINT 'Created dbo.NsdcCandidateStage.';
END
ELSE
BEGIN
    PRINT 'dbo.NsdcCandidateStage already exists.';
END

/*
    CHECKS (read only; no names or phone numbers shown)

    -- The last ten sync runs.
    SELECT TOP 10 Id, Status, [Trigger], Schemes, States, FromDate, ToDate, StartedAt, FinishedAt, PagesFetched, TotalReported, RecordsReceived,
           Inserted, Updated, Unchanged, Duplicates, Skipped, MarkedMissing, Returned, Error
    FROM dbo.NsdcSyncRuns ORDER BY Id DESC;

    -- The parts of the last run (one per scheme, or per scheme and state).
    SELECT * FROM dbo.NsdcSyncParts WHERE RunId = (SELECT MAX(Id) FROM dbo.NsdcSyncRuns) ORDER BY Scheme, State;

    -- Rows, candidates and "not seen" rows per scheme.
    SELECT Scheme, COUNT(*) AS Rows, COUNT(DISTINCT CandidateId) AS Candidates,
           SUM(CASE WHEN IsMissing = 1 THEN 1 ELSE 0 END) AS NotSeen
    FROM dbo.NsdcCandidates GROUP BY Scheme;

    -- Candidate state names that match no state in dbo.States (these candidates get no state language).
    SELECT c.CanState, COUNT(*) AS Rows
    FROM dbo.NsdcCandidates c
    WHERE NOT EXISTS (SELECT 1 FROM dbo.States s WHERE s.IsActive = 1
                      AND LOWER(REPLACE(s.StateName, '&', 'and')) = LOWER(REPLACE(c.CanState, '&', 'and')))
    GROUP BY c.CanState ORDER BY Rows DESC;
*/
