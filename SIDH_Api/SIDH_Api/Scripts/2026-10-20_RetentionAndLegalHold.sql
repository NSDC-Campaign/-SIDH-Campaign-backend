/*
    2026-10-20  Retention purge, legal hold and the deletion log
    ------------------------------------------------------------------
    DPDP controls RET-03 (deletion and erasure mechanism) and RET-07 (legal hold). Adds two tables.

      LegalHolds    A hold stops deletion (scheduled purge AND erasure) of the records it covers until it is lifted.
                      CampaignId    covers every record of that campaign (recipients, responses, message logs)
                      ReferenceId   covers every record of that person, in every campaign
                      Reference     the Client's reference for the hold (a ticket or letter number). Not personal data.
                      While ANY hold is active, the audit trail and API log are not purged either.
      DeletionLogs  One row per deletion step: what kind (Purge / Erasure), which data set, how many rows, how many were
                    kept because of a hold, whether it was only a dry run, who ran it and for which request.
                    SubjectHash is a one-way hash of the reference ID for an erasure, so the log can show that an
                    erasure happened without keeping the identifier that was erased.

    Nothing is deleted by this script. The purge itself is OFF until the Retention settings are configured
    (see Docs/Compliance/SIDH-PRIV-02).

    >>> RUN THIS BEFORE DEPLOYING THE BUILD THAT CONTAINS IT. <<<
    Idempotent: safe to run repeatedly.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;

IF OBJECT_ID('dbo.LegalHolds', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.LegalHolds
    (
        HoldId      BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_LegalHolds PRIMARY KEY,
        CampaignId  INT           NULL,
        ReferenceId NVARCHAR(100) NULL,
        Reference   NVARCHAR(100) NOT NULL,
        Note        NVARCHAR(200) NULL,
        CreatedBy   INT           NULL,
        CreatedDate DATETIME2     NOT NULL CONSTRAINT DF_LegalHolds_CreatedDate DEFAULT (SYSUTCDATETIME()),
        LiftedBy    INT           NULL,
        LiftedDate  DATETIME2     NULL,
        CONSTRAINT CK_LegalHolds_Target CHECK (CampaignId IS NOT NULL OR ReferenceId IS NOT NULL)
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LegalHolds_ActiveCampaign' AND object_id = OBJECT_ID('dbo.LegalHolds'))
    CREATE INDEX IX_LegalHolds_ActiveCampaign ON dbo.LegalHolds (CampaignId) WHERE LiftedDate IS NULL AND CampaignId IS NOT NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_LegalHolds_ActiveReference' AND object_id = OBJECT_ID('dbo.LegalHolds'))
    CREATE INDEX IX_LegalHolds_ActiveReference ON dbo.LegalHolds (ReferenceId) WHERE LiftedDate IS NULL AND ReferenceId IS NOT NULL;

IF OBJECT_ID('dbo.DeletionLogs', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.DeletionLogs
    (
        DeletionId   BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DeletionLogs PRIMARY KEY,
        RunDate      DATETIME2     NOT NULL CONSTRAINT DF_DeletionLogs_RunDate DEFAULT (SYSUTCDATETIME()),
        Kind         NVARCHAR(20)  NOT NULL,          -- Purge | Erasure
        DataSet      NVARCHAR(40)  NOT NULL,
        Criteria     NVARCHAR(200) NULL,              -- non-personal, e.g. "older than 24 months"
        RowsDeleted  INT           NOT NULL,
        RowsHeld     INT           NOT NULL CONSTRAINT DF_DeletionLogs_RowsHeld DEFAULT (0),
        DryRun       BIT           NOT NULL CONSTRAINT DF_DeletionLogs_DryRun DEFAULT (0),
        RequestRef   NVARCHAR(100) NULL,              -- the Client's request number, for an erasure
        SubjectHash  NVARCHAR(32)  NULL,              -- one-way hash of the reference ID, for an erasure
        PerformedBy  INT           NULL                -- NULL = the scheduled job
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_DeletionLogs_RunDate' AND object_id = OBJECT_ID('dbo.DeletionLogs'))
    CREATE INDEX IX_DeletionLogs_RunDate ON dbo.DeletionLogs (RunDate DESC);

SELECT t.name AS TableName, c.name AS ColumnName, ty.name AS DataType, c.is_nullable AS IsNullable
FROM   sys.columns c
JOIN   sys.tables  t  ON t.object_id = c.object_id
JOIN   sys.types   ty ON ty.user_type_id = c.user_type_id
WHERE  t.name IN ('LegalHolds', 'DeletionLogs')
ORDER  BY t.name, c.column_id;
