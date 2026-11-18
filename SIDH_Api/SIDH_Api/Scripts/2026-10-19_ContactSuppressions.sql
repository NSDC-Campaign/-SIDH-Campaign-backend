/*
    2026-10-19  Do-not-contact list (opt-out / suppression)
    ------------------------------------------------------------------
    DPDP control CON-03 / MARK-03: a person must be able to withdraw consent as easily as they gave it,
    and the withdrawal must stop further contact on every channel the Platform and its providers use.

    Adds one table. It holds NO names and NO phone numbers: only the person's SIDH reference ID, the
    channel the request covers, why it was recorded, and when and by whom.

      Channel   All | SMS | WhatsApp | Voice     ('Voice' covers agent-assisted calls and IVRS)
      Reason    CandidateRequest   the person used "Do not contact me" on their own form link (CreatedBy NULL)
                StaffRecorded      an operator recorded a request received by phone or e-mail
                ClientInstruction  the Client instructed it
                Other
      Note      short, NON-personal context (for example a ticket number). Never contact details.
      Removed*  removal is recorded, not deleted, so the history of who was excluded when is kept.

    A person can have only one ACTIVE row per channel (the filtered unique index).

    >>> RUN THIS BEFORE DEPLOYING THE BUILD THAT CONTAINS IT. <<<
    The build checks this table on every audience selection; without it, selecting an audience fails.
    The script is additive and harmless to the previous build.

    Idempotent: safe to run repeatedly.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;   -- required for the filtered indexes below

IF OBJECT_ID('dbo.ContactSuppressions', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ContactSuppressions
    (
        SuppressionId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ContactSuppressions PRIMARY KEY,
        ReferenceId   NVARCHAR(100) NOT NULL,
        Channel       NVARCHAR(20)  NOT NULL,
        Reason        NVARCHAR(30)  NOT NULL,
        Note          NVARCHAR(200) NULL,
        CreatedBy     INT           NULL,
        CreatedDate   DATETIME2     NOT NULL CONSTRAINT DF_ContactSuppressions_CreatedDate DEFAULT (SYSUTCDATETIME()),
        RemovedBy     INT           NULL,
        RemovedDate   DATETIME2     NULL,
        RemovedNote   NVARCHAR(200) NULL
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_ContactSuppressions_Active' AND object_id = OBJECT_ID('dbo.ContactSuppressions'))
    CREATE UNIQUE INDEX UX_ContactSuppressions_Active
        ON dbo.ContactSuppressions (ReferenceId, Channel) WHERE RemovedDate IS NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ContactSuppressions_ActiveByChannel' AND object_id = OBJECT_ID('dbo.ContactSuppressions'))
    CREATE INDEX IX_ContactSuppressions_ActiveByChannel
        ON dbo.ContactSuppressions (Channel) INCLUDE (ReferenceId) WHERE RemovedDate IS NULL;

SELECT c.name AS ColumnName, t.name AS DataType, c.max_length AS MaxLength, c.is_nullable AS IsNullable
FROM   sys.columns c
JOIN   sys.types   t ON t.user_type_id = c.user_type_id
WHERE  c.object_id = OBJECT_ID('dbo.ContactSuppressions')
ORDER  BY c.column_id;
