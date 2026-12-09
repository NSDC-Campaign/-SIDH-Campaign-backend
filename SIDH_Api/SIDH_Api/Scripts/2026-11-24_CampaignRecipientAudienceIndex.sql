/*
    2026-11-24  Faster audience resolution for large campaigns.

    The audience of a campaign (candidate list, review, push) reads that campaign's recipient rows:
        WHERE CampaignId = @id  ->  ReferenceId, FormSubmitted, SentDate
    IX_CampaignRecipients_Campaign_Reference has (CampaignId, ReferenceId) only, so SQL Server looked up every row in
    the table itself for the other two columns (1.2 lakh lookups for a campaign of that size), or scanned the table.
    This rebuilds the same index with those two columns included, so the read is one range of the index.

    Same name, same key columns, still not unique: nothing that uses the index changes. Safe to run more than once
    (it does nothing when the columns are already included). Rebuilding briefly locks the table: run it when no
    campaign is being pushed.
*/
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET NOCOUNT ON;

IF EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'dbo.CampaignRecipients') AND name = N'IX_CampaignRecipients_Campaign_Reference')
   AND (
        SELECT COUNT(*) FROM sys.index_columns ic
        JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
        JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
        WHERE i.object_id = OBJECT_ID(N'dbo.CampaignRecipients') AND i.name = N'IX_CampaignRecipients_Campaign_Reference'
          AND ic.is_included_column = 1 AND c.name IN (N'FormSubmitted', N'SentDate')) < 2
BEGIN
    CREATE NONCLUSTERED INDEX IX_CampaignRecipients_Campaign_Reference
        ON dbo.CampaignRecipients (CampaignId, ReferenceId)
        INCLUDE (FormSubmitted, SentDate)
        WITH (DROP_EXISTING = ON);
    PRINT 'IX_CampaignRecipients_Campaign_Reference rebuilt with FormSubmitted and SentDate included.';
END
ELSE IF NOT EXISTS (
        SELECT 1 FROM sys.indexes
        WHERE object_id = OBJECT_ID(N'dbo.CampaignRecipients') AND name = N'IX_CampaignRecipients_Campaign_Reference')
BEGIN
    CREATE NONCLUSTERED INDEX IX_CampaignRecipients_Campaign_Reference
        ON dbo.CampaignRecipients (CampaignId, ReferenceId)
        INCLUDE (FormSubmitted, SentDate);
    PRINT 'IX_CampaignRecipients_Campaign_Reference created.';
END
ELSE
    PRINT 'IX_CampaignRecipients_Campaign_Reference already includes FormSubmitted and SentDate; nothing to do.';
