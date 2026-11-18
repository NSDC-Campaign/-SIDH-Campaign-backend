/*
    Per-recipient language.

    Stores the language a candidate's message was sent in (resolved from their
    state during campaign execution), so the candidate form can be shown in the
    same language. A language code is not PII.

    Database-first project (no EF migrations) — run once. Idempotent.
*/

IF COL_LENGTH('dbo.CampaignRecipients', 'Language') IS NULL
    ALTER TABLE dbo.CampaignRecipients ADD Language NVARCHAR(10) NULL;
GO
