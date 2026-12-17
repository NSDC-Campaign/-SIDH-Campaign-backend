/*
    2026-12-16_CampaignSkips.sql
    ------------------------------------------------------------------
    Skipped candidates: the people a campaign meant to contact (SMS or the dialer) but did not, and why: no valid
    mobile number, asked not to be contacted, number flagged as wrong, held back because they did not answer an earlier
    campaign, sending failed, or not sent for another reason. One row per campaign and candidate. Reference ID, state
    and reason only: no names or numbers.

    Adds one new table and two indexes; no existing data changes. Safe to run more than once.
    Run it BEFORE deploying the API build that has the Skipped list: until the table exists, SMS sends and dialer
    pushes still work, but the Skipped tab and chart show an error.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.CampaignSkips', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CampaignSkips
    (
        CampaignSkipId  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CampaignSkips PRIMARY KEY,
        -- Deleting a campaign deletes its skipped list.
        CampaignId      INT            NOT NULL CONSTRAINT FK_CampaignSkips_Campaign REFERENCES dbo.Campaigns (CampaignId) ON DELETE CASCADE,
        ReferenceId     NVARCHAR(100)  NOT NULL,
        Channel         NVARCHAR(30)   NOT NULL,
        Reason          NVARCHAR(30)   NOT NULL,
        Detail          NVARCHAR(300)  NULL,
        StateId         INT            NULL,
        SkippedAt       DATETIME2      NOT NULL CONSTRAINT DF_CampaignSkips_SkippedAt DEFAULT (SYSUTCDATETIME())
    );
    PRINT 'Created dbo.CampaignSkips.';
END
ELSE
    PRINT 'dbo.CampaignSkips already exists.';

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CampaignSkips_Campaign_Reference' AND object_id = OBJECT_ID('dbo.CampaignSkips'))
    CREATE UNIQUE NONCLUSTERED INDEX UX_CampaignSkips_Campaign_Reference ON dbo.CampaignSkips (CampaignId, ReferenceId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CampaignSkips_Campaign_Reason' AND object_id = OBJECT_ID('dbo.CampaignSkips'))
    CREATE NONCLUSTERED INDEX IX_CampaignSkips_Campaign_Reason ON dbo.CampaignSkips (CampaignId, Reason) INCLUDE (SkippedAt, StateId);

PRINT 'Done.';
