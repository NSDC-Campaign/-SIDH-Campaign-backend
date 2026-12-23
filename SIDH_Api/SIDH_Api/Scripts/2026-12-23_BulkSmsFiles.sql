/*
    2026-12-23_BulkSmsFiles.sql
    ------------------------------------------------------------------
    Bulk SMS through Tata Tele: the platform builds one Excel file (up to 1.5 lakh people) and uploads it. Each upload
    becomes one campaign on the Tata Tele portal, in one language. A campaign here can have several files and languages.

    Adds:
      1. dbo.CampaignSmsTemplates             which SMS template a campaign sends in each language ("en", "hi").
      2. SMSTemplateLanguage.DltTemplateId    the DLT template ID of each language (each language is its own DLT template).
      3. dbo.CampaignSmsFiles                 one row per uploaded file: Tata Tele's campaign ID, number of people, status.
      4. SMSLogs.CampaignSmsFileId            which file a person's SMS was in, so an unconfirmed file can be sent again.

    No names, phone numbers, form links or Excel files are stored in any of these.

    Only adds; no existing data is changed or deleted. Safe to run more than once.
    Run it BEFORE deploying the API build that sends SMS by file: that build reads these columns, and campaign, template
    and SMS screens fail with "Invalid column name" until they exist. The current build is not affected by them.
*/
SET NOCOUNT ON;

-- 1. The template of each language an SMS campaign is sent in.
IF OBJECT_ID('dbo.CampaignSmsTemplates', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CampaignSmsTemplates
    (
        CampaignId  INT          NOT NULL,
        Language    NVARCHAR(10) NOT NULL,        -- "hi", "en"
        TemplateId  INT          NOT NULL,
        CONSTRAINT PK_CampaignSmsTemplates PRIMARY KEY (CampaignId, Language),
        CONSTRAINT FK_CampaignSmsTemplates_Campaigns FOREIGN KEY (CampaignId)
            REFERENCES dbo.Campaigns (CampaignId) ON DELETE CASCADE,
        CONSTRAINT FK_CampaignSmsTemplates_Template FOREIGN KEY (TemplateId)
            REFERENCES dbo.SMSTemplateMaster (TemplateId)
    );
    PRINT 'Created dbo.CampaignSmsTemplates.';
END
ELSE
    PRINT 'dbo.CampaignSmsTemplates already exists.';

-- 2. The DLT template ID of each language. Filled in from Tata Tele's own template list.
IF COL_LENGTH('dbo.SMSTemplateLanguage', 'DltTemplateId') IS NULL
BEGIN
    ALTER TABLE dbo.SMSTemplateLanguage ADD DltTemplateId NVARCHAR(100) NULL;
    PRINT 'Added SMSTemplateLanguage.DltTemplateId.';
END
ELSE
    PRINT 'SMSTemplateLanguage.DltTemplateId already exists.';

-- 3. One row per file.
IF OBJECT_ID('dbo.CampaignSmsFiles', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CampaignSmsFiles
    (
        CampaignSmsFileId   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CampaignSmsFiles PRIMARY KEY,
        -- The send this file belongs to (and through it, the campaign). Deleting the send deletes its file rows.
        CampaignRunId       INT            NOT NULL CONSTRAINT FK_CampaignSmsFiles_Run REFERENCES dbo.CampaignRuns (CampaignRunId) ON DELETE CASCADE,
        FileNumber          INT            NOT NULL,        -- 1, 2, 3... within the send
        Status              NVARCHAR(20)   NOT NULL,        -- Preparing, Submitted, Unconfirmed or Failed
        PeopleCount         INT            NOT NULL CONSTRAINT DF_CampaignSmsFiles_People DEFAULT (0),
        FileSizeBytes       INT            NULL,
        -- What was sent, kept as it was at the time.
        Language            NVARCHAR(10)   NOT NULL,
        DltTemplateId       NVARCHAR(100)  NOT NULL,
        -- Tata Tele's ID for this upload. NULL until it accepts the file.
        ProviderCampaignId  NVARCHAR(100)  NULL,
        ErrorMessage        NVARCHAR(1000) NULL,
        CreatedDate         DATETIME2      NOT NULL CONSTRAINT DF_CampaignSmsFiles_Created DEFAULT (SYSUTCDATETIME()),
        -- Set just before the upload starts. If the server stops after this and there is no answer, the file is Unconfirmed.
        UploadStartedDate   DATETIME2      NULL,
        SubmittedDate       DATETIME2      NULL,
        -- Who checked an Unconfirmed file on the Tata Tele portal and chose "Sent" or "Send again", and when.
        ResolvedBy          INT            NULL,
        ResolvedDate        DATETIME2      NULL
    );
    PRINT 'Created dbo.CampaignSmsFiles.';
END
ELSE
    PRINT 'dbo.CampaignSmsFiles already exists.';

-- A send never has the same file number twice.
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_CampaignSmsFiles_Run_Number' AND object_id = OBJECT_ID('dbo.CampaignSmsFiles'))
BEGIN
    CREATE UNIQUE NONCLUSTERED INDEX UX_CampaignSmsFiles_Run_Number ON dbo.CampaignSmsFiles (CampaignRunId, FileNumber);
    PRINT 'Created UX_CampaignSmsFiles_Run_Number.';
END

-- 4. Which file an SMS was in. NULL on existing rows. A plain number without a foreign key, so clearing old data stays simple.
IF COL_LENGTH('dbo.SMSLogs', 'CampaignSmsFileId') IS NULL
BEGIN
    ALTER TABLE dbo.SMSLogs ADD CampaignSmsFileId INT NULL;
    PRINT 'Added SMSLogs.CampaignSmsFileId.';
END
ELSE
    PRINT 'SMSLogs.CampaignSmsFileId already exists.';

PRINT 'Done.';

/*
    CHECK (read only): all four should show a number, not NULL.
    SELECT OBJECT_ID('dbo.CampaignSmsTemplates', 'U')             AS SmsTemplatesTable,
           COL_LENGTH('dbo.SMSTemplateLanguage', 'DltTemplateId') AS LanguageDltId,
           OBJECT_ID('dbo.CampaignSmsFiles', 'U')                 AS SmsFilesTable,
           COL_LENGTH('dbo.SMSLogs', 'CampaignSmsFileId')         AS LogFileId;
*/
