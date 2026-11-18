/*
    2026-10-23  Correction of a person's submitted answers, with a record of what changed
    ------------------------------------------------------------------
    DPDP controls RIGHT-02 (a Data Principal can have inaccurate or incomplete data corrected) and RIGHT-06 (the
    request is tied to the Client's own verified request number).

    Adds:
      ResponseCorrections   one row per field changed on a submitted response. The old and the new value are kept
                            so the change can be explained and, if a correction was itself wrong, put back.
                                ResponseId        the response that was corrected (rows are deleted with it)
                                FieldName         which answer
                                OldValue/NewValue the value before and after (NULL = the answer was empty or has been cleared)
                                Reason            why, in the staff member's words (no personal data to be typed here)
                                RequestReference  the Client's request number
                                CorrectedBy       the staff user (Users.UserId)
                                CorrectedDate     when (UTC)

    The rows hold personal data (the answers), so they follow the answers: ON DELETE CASCADE from FormResponses means
    the retention purge and the erasure of a person remove their corrections in the same statement, with no change to
    either routine.

    >>> RUN THIS BEFORE DEPLOYING THE BUILD THAT CONTAINS IT. <<<
    Idempotent: safe to run repeatedly. Existing data is not changed.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;

IF OBJECT_ID('dbo.ResponseCorrections', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.ResponseCorrections
    (
        CorrectionId     BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ResponseCorrections PRIMARY KEY,
        ResponseId       BIGINT         NOT NULL,
        FieldName        NVARCHAR(100)  NOT NULL,
        OldValue         NVARCHAR(MAX)  NULL,
        NewValue         NVARCHAR(MAX)  NULL,
        Reason           NVARCHAR(300)  NOT NULL,
        RequestReference NVARCHAR(100)  NULL,
        CorrectedBy      INT            NULL,
        CorrectedDate    DATETIME2      NOT NULL CONSTRAINT DF_ResponseCorrections_CorrectedDate DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_ResponseCorrections_FormResponses
            FOREIGN KEY (ResponseId) REFERENCES dbo.FormResponses (ResponseId) ON DELETE CASCADE
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_ResponseCorrections_ResponseId' AND object_id = OBJECT_ID('dbo.ResponseCorrections'))
    CREATE INDEX IX_ResponseCorrections_ResponseId ON dbo.ResponseCorrections (ResponseId, CorrectionId);
GO
