/*
    2026-12-09_CampaignRuns.sql
    ------------------------------------------------------------------
    Background sending: the operator presses Send once and the server sends to the whole audience in batches, with
    progress, Pause, Resume and Stop. Each such send is one row here (counts and status only: no names or numbers).

    Adds one new table and two indexes; no existing data changes. Safe to run more than once.
    Run it BEFORE deploying the API build that has background sending: until the table exists, the Send SMS button
    fails with "Invalid object name 'dbo.CampaignRuns'".
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.CampaignRuns', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CampaignRuns
    (
        CampaignRunId       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CampaignRuns PRIMARY KEY,
        CampaignId          INT            NOT NULL CONSTRAINT FK_CampaignRuns_Campaign REFERENCES dbo.Campaigns (CampaignId),
        Channel             NVARCHAR(20)   NOT NULL,
        Status              NVARCHAR(20)   NOT NULL,
        Total               INT            NOT NULL CONSTRAINT DF_CampaignRuns_Total DEFAULT (0),
        Sent                INT            NOT NULL CONSTRAINT DF_CampaignRuns_Sent DEFAULT (0),
        Failed              INT            NOT NULL CONSTRAINT DF_CampaignRuns_Failed DEFAULT (0),
        NotSent             INT            NOT NULL CONSTRAINT DF_CampaignRuns_NotSent DEFAULT (0),
        ExcludedAlreadySent INT            NOT NULL CONSTRAINT DF_CampaignRuns_ExAlready DEFAULT (0),
        ExcludedPending     INT            NOT NULL CONSTRAINT DF_CampaignRuns_ExPending DEFAULT (0),
        ExcludedOptedOut    INT            NOT NULL CONSTRAINT DF_CampaignRuns_ExOptedOut DEFAULT (0),
        ExcludedWrongNumber INT            NOT NULL CONSTRAINT DF_CampaignRuns_ExWrong DEFAULT (0),
        ExcludedResponded   INT            NOT NULL CONSTRAINT DF_CampaignRuns_ExResponded DEFAULT (0),
        StartLogId          BIGINT         NOT NULL CONSTRAINT DF_CampaignRuns_StartLogId DEFAULT (0),
        LastReferenceId     NVARCHAR(200)  NULL,
        RequestJson         NVARCHAR(MAX)  NOT NULL,
        StoppedReason       NVARCHAR(1000) NULL,
        LastError           NVARCHAR(1000) NULL,
        StartedBy           INT            NOT NULL,
        CreatedDate         DATETIME2      NOT NULL CONSTRAINT DF_CampaignRuns_Created DEFAULT (SYSUTCDATETIME()),
        UpdatedDate         DATETIME2      NOT NULL CONSTRAINT DF_CampaignRuns_Updated DEFAULT (SYSUTCDATETIME()),
        FinishedDate        DATETIME2      NULL,
        LeaseOwner          NVARCHAR(100)  NULL,
        LeaseUntil          DATETIME2      NULL
    );
    PRINT 'Created dbo.CampaignRuns.';
END
ELSE
BEGIN
    PRINT 'dbo.CampaignRuns already exists; nothing to do.';
END

-- The page reads the newest run of a campaign.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CampaignRuns_Campaign' AND object_id = OBJECT_ID('dbo.CampaignRuns'))
BEGIN
    CREATE INDEX IX_CampaignRuns_Campaign ON dbo.CampaignRuns (CampaignId, CampaignRunId DESC);
    PRINT 'Created IX_CampaignRuns_Campaign.';
END

-- At most one unfinished run per campaign, so two clicks (or two people) cannot send the same campaign twice at once.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CampaignRuns_OneActive' AND object_id = OBJECT_ID('dbo.CampaignRuns'))
BEGIN
    CREATE UNIQUE INDEX UX_CampaignRuns_OneActive ON dbo.CampaignRuns (CampaignId)
        WHERE Status IN (N'Running', N'Paused', N'Halted');
    PRINT 'Created UX_CampaignRuns_OneActive.';
END
