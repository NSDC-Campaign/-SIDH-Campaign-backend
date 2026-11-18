/*
    2026-08-25  Form-response disposition (agreement clause 7 terminal outcomes)
    ------------------------------------------------------------------
    Adds the outcome of an interaction to FormResponses, so a submission that
    ENDED EARLY can be told apart from one that was answered in full:

      Disposition  'Completed'            the survey was answered through to the end
                   'WrongContact'         clause 7 Q1 answered No — not the candidate
                   'TrainingNotConfirmed' clause 7 Q2 answered No — training denied

    Clause 7 requires both early exits to "close the record" with their own code.
    Without this column those interactions are indistinguishable from a completed
    survey, and every response-rate figure silently counts wrong numbers as
    respondents.

    Existing rows ARE backfilled to 'Completed' — unlike Channel, the value here
    is knowable: every submission recorded before this feature existed ran to the
    end by definition. Backfilling also means every dashboard figure returns the
    SAME number the day this ships; the counts only begin to diverge once the form
    renderer starts sending dispositions.

    The vocabulary is enforced in code (Helpers/ResponseDisposition.cs), not by a
    CHECK constraint: clause 7 allows new codes through the Change Request process,
    and a constraint would turn each of those into a schema migration.

    No PII is introduced — a disposition describes the interaction, not the person.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.FormResponses', 'Disposition') IS NULL
BEGIN
    ALTER TABLE dbo.FormResponses ADD Disposition NVARCHAR(40) NULL;
END
GO

-- Every submission recorded before this feature existed ran to completion.
-- Batched: FormResponses grows without bound, and a single UPDATE over a large
-- table holds locks for the whole run.
WHILE 1 = 1
BEGIN
    UPDATE TOP (5000) dbo.FormResponses
    SET Disposition = 'Completed'
    WHERE Disposition IS NULL;

    IF @@ROWCOUNT = 0 BREAK;
END
GO

-- Reporting filters on (FormId, Disposition) now that "responded" means
-- "completed", not merely "submitted".
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_FormResponses_Form_Disposition'
               AND object_id = OBJECT_ID('dbo.FormResponses'))
BEGIN
    CREATE INDEX IX_FormResponses_Form_Disposition
        ON dbo.FormResponses (FormId, Disposition) INCLUDE (CampaignId);
END
GO
