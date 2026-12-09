/*
    2026-12-09_FormOpens.sql
    ------------------------------------------------------------------
    New table dbo.FormOpens: counts candidates opening their form link, by the kind of device they used
    (Android, iPhone / iPad, Keypad phone, Computer, Unknown). It feeds the "Device used" charts on the campaign page
    and the form responses page.

    One row per campaign, candidate (reference ID) and device kind. Opening the link again on the same kind of device
    adds 1 to OpenCount. It holds no name, phone number, full browser text or screen size.

    Safe to run more than once. Run it BEFORE deploying the API that uses it. If the API goes first, forms and
    charts still work (opens are just not counted), but the retention purge and "erase a person" fail until it is run.

    Old rows are removed by the retention purge with the message logs (Retention__Months__MessageLogs), and with
    the person when a person is erased. Rows go with their campaign when a campaign is deleted.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.FormOpens', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.FormOpens
    (
        FormOpenId       BIGINT IDENTITY(1,1) NOT NULL,
        CampaignId       INT           NOT NULL,
        ReferenceId      NVARCHAR(100) NOT NULL,
        DeviceGroup      NVARCHAR(20)  NOT NULL,   -- Android, iPhone / iPad, Keypad phone, Computer, Unknown
        UserAgent        NVARCHAR(100) NULL,       -- short summary only, e.g. 'Chrome/Android/mobile'
        OpenCount        INT           NOT NULL CONSTRAINT DF_FormOpens_OpenCount DEFAULT (1),
        FirstOpenedDate  DATETIME2(0)  NOT NULL,
        LastOpenedDate   DATETIME2(0)  NOT NULL,
        CONSTRAINT PK_FormOpens PRIMARY KEY CLUSTERED (FormOpenId),
        CONSTRAINT FK_FormOpens_Campaigns FOREIGN KEY (CampaignId)
            REFERENCES dbo.Campaigns (CampaignId) ON DELETE CASCADE
    );

    PRINT 'Created dbo.FormOpens.';
END
ELSE
    PRINT 'dbo.FormOpens already exists.';

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_FormOpens_Campaign_Reference_Device'
                                           AND object_id = OBJECT_ID('dbo.FormOpens'))
BEGIN
    CREATE UNIQUE INDEX UX_FormOpens_Campaign_Reference_Device
        ON dbo.FormOpens (CampaignId, ReferenceId, DeviceGroup);
    PRINT 'Created index UX_FormOpens_Campaign_Reference_Device.';
END;

-- Retention purge and person erasure look rows up by these.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_FormOpens_ReferenceId'
                                           AND object_id = OBJECT_ID('dbo.FormOpens'))
    CREATE INDEX IX_FormOpens_ReferenceId ON dbo.FormOpens (ReferenceId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_FormOpens_LastOpenedDate'
                                           AND object_id = OBJECT_ID('dbo.FormOpens'))
    CREATE INDEX IX_FormOpens_LastOpenedDate ON dbo.FormOpens (LastOpenedDate);

-- Check
SELECT COUNT(*) AS FormOpensRows FROM dbo.FormOpens;
