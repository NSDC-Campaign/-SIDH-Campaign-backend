/*
    PII remediation: the platform must not store any phone-derived data. The
    candidate's number is now resolved transiently from SIDH by ReferenceId and
    never persisted, so the masked-number column is removed from the SMS log.

    Database-first project (no EF migrations) — run once against the target
    database when deploying this change. Idempotent.
*/

IF COL_LENGTH('dbo.SMSLogs', 'MobileMasked') IS NOT NULL
    ALTER TABLE dbo.SMSLogs DROP COLUMN MobileMasked;
GO
