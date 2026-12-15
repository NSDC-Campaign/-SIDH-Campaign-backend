/*
    2026-12-15_ShortFormLinks.sql
    ------------------------------------------------------------------
    Short form links in SMS (e.g. nsdcpmkvy4.in/f/k7m2xq9bh4tw).

    New campaign recipients now get a 12-character random code in dbo.CampaignRecipients.Token instead of the
    64-character one. This script makes the index on Token UNIQUE, so the database itself refuses a code that is
    already taken (the API then picks a fresh one).

    No data changes. If two rows already share a Token, the script lists how many and stops without changing anything.
    Safe to run more than once. Run it BEFORE deploying the API version with short links.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @duplicates INT =
(
    SELECT COUNT(*) FROM (
        SELECT Token FROM dbo.CampaignRecipients GROUP BY Token HAVING COUNT(*) > 1
    ) AS d
);

IF @duplicates > 0
BEGIN
    RAISERROR('%d token value(s) are used by more than one recipient. Nothing was changed; please send this message to the developers.', 16, 1, @duplicates);
    RETURN;
END;

IF EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID('dbo.CampaignRecipients') AND name = 'IX_CampaignRecipients_Token' AND is_unique = 1)
BEGIN
    PRINT 'IX_CampaignRecipients_Token is already unique. Nothing to do.';
    RETURN;
END;

BEGIN TRANSACTION;

IF EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE object_id = OBJECT_ID('dbo.CampaignRecipients') AND name = 'IX_CampaignRecipients_Token')
    DROP INDEX IX_CampaignRecipients_Token ON dbo.CampaignRecipients;

CREATE UNIQUE NONCLUSTERED INDEX IX_CampaignRecipients_Token ON dbo.CampaignRecipients (Token);

COMMIT TRANSACTION;

PRINT 'IX_CampaignRecipients_Token is now unique.';
