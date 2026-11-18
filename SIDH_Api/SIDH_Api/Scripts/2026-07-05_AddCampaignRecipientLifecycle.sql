/*
    Adds the recipient-lifecycle timestamp columns and supporting indexes used by
    automatic CampaignRecipient tracking (SMS / WhatsApp / IVRS).

    Database-first project (no EF migrations) — run this once against the target
    database BEFORE restarting the API with the new entity fields. Idempotent.
*/

IF COL_LENGTH('dbo.CampaignRecipients', 'SentDate') IS NULL
    ALTER TABLE dbo.CampaignRecipients ADD SentDate datetime2 NULL;
GO

IF COL_LENGTH('dbo.CampaignRecipients', 'DeliveredDate') IS NULL
    ALTER TABLE dbo.CampaignRecipients ADD DeliveredDate datetime2 NULL;
GO

IF COL_LENGTH('dbo.CampaignRecipients', 'SubmittedDate') IS NULL
    ALTER TABLE dbo.CampaignRecipients ADD SubmittedDate datetime2 NULL;
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_CampaignRecipients_Token'
      AND object_id = OBJECT_ID('dbo.CampaignRecipients'))
    CREATE INDEX IX_CampaignRecipients_Token
        ON dbo.CampaignRecipients (Token);
GO

IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_CampaignRecipients_Campaign_Reference'
      AND object_id = OBJECT_ID('dbo.CampaignRecipients'))
    CREATE INDEX IX_CampaignRecipients_Campaign_Reference
        ON dbo.CampaignRecipients (CampaignId, ReferenceId);
GO
