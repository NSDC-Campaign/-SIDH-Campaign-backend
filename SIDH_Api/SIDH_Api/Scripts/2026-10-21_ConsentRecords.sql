/*
    2026-10-21  Consent records: proof of when, how and for what a person agreed (or withdrew)
    ------------------------------------------------------------------
    DPDP controls CON-01 / CON-02 (consent that can be shown), CON-05 (records that cannot be quietly altered) and
    NOT-06 (which version of the privacy notice a person saw).

    Adds:
      ConsentRecords          one row per consent EVENT (Given or Withdrawn). Rows are never edited: a withdrawal is a
                              new row, so the history is kept.
                                ReferenceId     the person's SIDH reference ID (no name, no number)
                                CampaignId/FormId/ResponseId   what it was given for (null for a general withdrawal)
                                Event           Given | Withdrawn
                                Purpose         what the person agreed to, in words (derived on the server, not typed by the caller)
                                NoticeVersion   the version of the privacy notice that was shown
                                Method          FormCheckbox | AgentOnCall | FormLink | Staff
                                PrevHash/RowHash  a SHA-256 chain over this person's events, so an edited, removed-from-the-middle
                                                or forged row is detected when the chain is re-checked
      FormResponses.NoticeVersion   the notice version shown when the form was submitted
      TR_ConsentRecords_AppendOnly  a trigger that REFUSES every UPDATE, and every DELETE unless the Platform's own
                                    purge/erasure code has set the session flag (SESSION_CONTEXT 'consent_delete' = 1).
                                    So a stray statement cannot change or remove consent evidence; only the retention and
                                    erasure functions (which are logged) can remove it, when its period ends or a person is erased.

    >>> RUN THIS BEFORE DEPLOYING THE BUILD THAT CONTAINS IT. <<<
    Idempotent: safe to run repeatedly. Existing data is not changed.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;

IF OBJECT_ID('dbo.ConsentRecords', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ConsentRecords
    (
        ConsentId     BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ConsentRecords PRIMARY KEY,
        ReferenceId   NVARCHAR(100) NOT NULL,
        CampaignId    INT           NULL,
        FormId        INT           NULL,
        ResponseId    BIGINT        NULL,
        Event         NVARCHAR(12)  NOT NULL,
        Purpose       NVARCHAR(300) NOT NULL,
        NoticeVersion NVARCHAR(30)  NULL,
        Method        NVARCHAR(30)  NOT NULL,
        Channel       NVARCHAR(30)  NULL,
        RecordedAt    DATETIME2     NOT NULL CONSTRAINT DF_ConsentRecords_RecordedAt DEFAULT (SYSUTCDATETIME()),
        PrevHash      CHAR(64)      NULL,
        RowHash       CHAR(64)      NOT NULL,
        CONSTRAINT CK_ConsentRecords_Event CHECK (Event IN (N'Given', N'Withdrawn'))
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ConsentRecords_Reference' AND object_id = OBJECT_ID('dbo.ConsentRecords'))
    CREATE INDEX IX_ConsentRecords_Reference ON dbo.ConsentRecords (ReferenceId, ConsentId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ConsentRecords_RecordedAt' AND object_id = OBJECT_ID('dbo.ConsentRecords'))
    CREATE INDEX IX_ConsentRecords_RecordedAt ON dbo.ConsentRecords (RecordedAt);

IF COL_LENGTH('dbo.FormResponses', 'NoticeVersion') IS NULL
    ALTER TABLE dbo.FormResponses ADD NoticeVersion NVARCHAR(30) NULL;
GO

-- Append-only. CREATE OR ALTER makes the script safe to run again.
CREATE OR ALTER TRIGGER dbo.TR_ConsentRecords_AppendOnly
ON dbo.ConsentRecords
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (SELECT 1 FROM inserted)
    BEGIN
        THROW 51001, 'Consent records cannot be changed. Record a new event instead.', 1;
    END

    -- DELETE: allowed only for the Platform's own retention / erasure code, which sets the flag first and is logged.
    IF ISNULL(CONVERT(INT, SESSION_CONTEXT(N'consent_delete')), 0) <> 1
    BEGIN
        THROW 51002, 'Consent records can only be deleted by the Platform retention or erasure function.', 1;
    END

    DELETE c FROM dbo.ConsentRecords c INNER JOIN deleted d ON d.ConsentId = c.ConsentId;
END
GO

SELECT c.name AS ColumnName, t.name AS DataType, c.is_nullable AS IsNullable
FROM   sys.columns c
JOIN   sys.types   t ON t.user_type_id = c.user_type_id
WHERE  c.object_id = OBJECT_ID('dbo.ConsentRecords')
ORDER  BY c.column_id;
