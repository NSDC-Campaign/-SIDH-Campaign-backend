/*
    2026-07-12  Form-response reporting indexes
    ------------------------------------------------------------------
    Read-side support for browsing/filtering stored form submissions
    (api/forms/{formId}/response-schema and .../responses).

    No schema change — the FormResponses / FormResponseDetails tables
    already exist (2026-07-07_FormArchitecture.sql). These indexes keep
    the dynamic per-field filters (EXISTS on FieldName = @f AND
    FieldValue = @v) and the by-form/date listing efficient at scale.

    Idempotent: safe to run repeatedly.
*/

-- Per-field filter lookups. FieldValue is NVARCHAR(MAX), which cannot be an
-- index KEY column, so it is carried as an INCLUDE (large types are allowed
-- as non-key columns). Keyed on FieldName; FieldValue + ResponseId are then
-- available in the index for the correlated EXISTS and the GROUP BY breakdown.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
    WHERE name = 'IX_FormResponseDetails_Field_Value'
      AND object_id = OBJECT_ID('dbo.FormResponseDetails'))
    CREATE INDEX IX_FormResponseDetails_Field_Value
        ON dbo.FormResponseDetails (FieldName)
        INCLUDE (ResponseId, FieldValue);
GO

-- Listing responses for a form, newest first.
IF NOT EXISTS (SELECT 1 FROM sys.indexes
    WHERE name = 'IX_FormResponses_Form_Submitted'
      AND object_id = OBJECT_ID('dbo.FormResponses'))
    CREATE INDEX IX_FormResponses_Form_Submitted
        ON dbo.FormResponses (FormId, SubmittedDate DESC);
GO
