/*
    2026-08-22  Candidate state captured at form submission (by id)
    ------------------------------------------------------------------
    Stores the candidate's state on each form response, keyed by
    States.StateId — the id, not the state name, is the unique state
    identifier throughout the application; names are presentation only.

    The id is resolved from the candidate's SIDH record at submission
    time, so responses can be filtered/reported by region. This is
    coarse geography, not an address — the PII posture is unchanged.

    No backfill: state was not captured before this column existed and
    cannot be reconstructed reliably after the fact.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.FormResponses', 'StateId') IS NULL
BEGIN
    ALTER TABLE dbo.FormResponses ADD StateId INT NULL;
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys
    WHERE name = 'FK_FormResponses_States'
      AND parent_object_id = OBJECT_ID('dbo.FormResponses'))
BEGIN
    ALTER TABLE dbo.FormResponses WITH CHECK
        ADD CONSTRAINT FK_FormResponses_States
        FOREIGN KEY (StateId) REFERENCES dbo.States (StateId);
END
GO

-- The responses view filters by state, per form.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
    WHERE name = 'IX_FormResponses_StateId'
      AND object_id = OBJECT_ID('dbo.FormResponses'))
    CREATE INDEX IX_FormResponses_StateId
        ON dbo.FormResponses (StateId);
GO
