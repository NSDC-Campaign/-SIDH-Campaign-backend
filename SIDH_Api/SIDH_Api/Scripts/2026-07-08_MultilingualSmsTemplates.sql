/*
    Multilingual, personalized SMS templates.

    - States: state -> language mapping (adds LanguageCode/IsActive if the table
      already exists; creates + seeds it otherwise).
    - SMSTemplateMaster / SMSTemplateLanguage: template identity + per-language body.
    - Campaigns.SmsTemplateId + CampaignStates: campaign targeting.

    Database-first project (no EF migrations) — run once. Idempotent.
*/

------------------------------------------------------------------- States
IF OBJECT_ID('dbo.States', 'U') IS NULL
    CREATE TABLE dbo.States
    (
        StateId INT IDENTITY (1, 1) NOT NULL CONSTRAINT PK_States PRIMARY KEY,
        StateName NVARCHAR(100) NOT NULL,
        LanguageCode NVARCHAR(10) NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_States_IsActive DEFAULT (1)
    );
GO
IF COL_LENGTH('dbo.States', 'LanguageCode') IS NULL
    ALTER TABLE dbo.States ADD LanguageCode NVARCHAR(10) NULL;
GO
IF COL_LENGTH('dbo.States', 'IsActive') IS NULL
    ALTER TABLE dbo.States ADD IsActive BIT NOT NULL CONSTRAINT DF_States_IsActive DEFAULT (1);
GO

-- Seed a starter set with language mappings when the table is empty.
IF NOT EXISTS (SELECT 1 FROM dbo.States)
    INSERT INTO dbo.States (StateName, LanguageCode, IsActive) VALUES
        (N'Haryana', 'hi', 1),
        (N'Delhi', 'hi', 1),
        (N'Uttar Pradesh', 'hi', 1),
        (N'Maharashtra', 'mr', 1),
        (N'Punjab', 'pa', 1),
        (N'Karnataka', 'en', 1),
        (N'Tamil Nadu', 'en', 1);
GO

------------------------------------------------------------------- SMS templates
IF OBJECT_ID('dbo.SMSTemplateMaster', 'U') IS NULL
    CREATE TABLE dbo.SMSTemplateMaster
    (
        TemplateId INT IDENTITY (1, 1) NOT NULL CONSTRAINT PK_SMSTemplateMaster PRIMARY KEY,
        TemplateName NVARCHAR(200) NOT NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_SMSTemplateMaster_IsActive DEFAULT (1),
        CreatedDate DATETIME2 NOT NULL CONSTRAINT DF_SMSTemplateMaster_CreatedDate DEFAULT (sysutcdatetime()),
        CreatedBy INT NULL
    );
GO

IF OBJECT_ID('dbo.SMSTemplateLanguage', 'U') IS NULL
    CREATE TABLE dbo.SMSTemplateLanguage
    (
        TemplateLanguageId INT IDENTITY (1, 1) NOT NULL CONSTRAINT PK_SMSTemplateLanguage PRIMARY KEY,
        TemplateId INT NOT NULL,
        Language NVARCHAR(20) NOT NULL,
        TemplateContent NVARCHAR(MAX) NOT NULL,
        IsActive BIT NOT NULL CONSTRAINT DF_SMSTemplateLanguage_IsActive DEFAULT (1),
        CONSTRAINT FK_SMSTemplateLanguage_SMSTemplateMaster
            FOREIGN KEY (TemplateId) REFERENCES dbo.SMSTemplateMaster (TemplateId) ON DELETE CASCADE
    );
GO
IF NOT EXISTS (
    SELECT 1 FROM sys.indexes
    WHERE name = 'IX_SMSTemplateLanguage_Template_Language'
      AND object_id = OBJECT_ID('dbo.SMSTemplateLanguage'))
    CREATE INDEX IX_SMSTemplateLanguage_Template_Language
        ON dbo.SMSTemplateLanguage (TemplateId, Language);
GO

------------------------------------------------------------------- Campaign targeting
IF COL_LENGTH('dbo.Campaigns', 'SmsTemplateId') IS NULL
    ALTER TABLE dbo.Campaigns ADD SmsTemplateId INT NULL;
GO
IF NOT EXISTS (SELECT 1 FROM sys.foreign_keys WHERE name = 'FK_Campaigns_SMSTemplateMaster')
    ALTER TABLE dbo.Campaigns ADD CONSTRAINT FK_Campaigns_SMSTemplateMaster
        FOREIGN KEY (SmsTemplateId) REFERENCES dbo.SMSTemplateMaster (TemplateId);
GO

IF OBJECT_ID('dbo.CampaignStates', 'U') IS NULL
    CREATE TABLE dbo.CampaignStates
    (
        CampaignId INT NOT NULL,
        StateId INT NOT NULL,
        CONSTRAINT PK_CampaignStates PRIMARY KEY (CampaignId, StateId),
        CONSTRAINT FK_CampaignStates_Campaigns
            FOREIGN KEY (CampaignId) REFERENCES dbo.Campaigns (CampaignId) ON DELETE CASCADE,
        CONSTRAINT FK_CampaignStates_States
            FOREIGN KEY (StateId) REFERENCES dbo.States (StateId)
    );
GO

------------------------------------------------------------------- Sample template
IF NOT EXISTS (SELECT 1 FROM dbo.SMSTemplateMaster WHERE TemplateName = N'Registration')
BEGIN
    DECLARE @tid INT;
    INSERT INTO dbo.SMSTemplateMaster (TemplateName, IsActive) VALUES (N'Registration', 1);
    SET @tid = SCOPE_IDENTITY();
    INSERT INTO dbo.SMSTemplateLanguage (TemplateId, Language, TemplateContent, IsActive) VALUES
        (@tid, 'en', N'Hi {{CandidateName}}, please complete your registration for {{State}}. {{FormLink}}', 1),
        (@tid, 'hi', N'नमस्ते {{CandidateName}}, कृपया {{State}} के लिए अपना पंजीकरण पूरा करें। {{FormLink}}', 1),
        (@tid, 'mr', N'नमस्कार {{CandidateName}}, कृपया {{State}} साठी तुमची नोंदणी पूर्ण करा. {{FormLink}}', 1),
        (@tid, 'pa', N'ਹੈਲੋ {{CandidateName}}, ਕਿਰਪਾ ਕਰਕੇ {{State}} ਲਈ ਆਪਣੀ ਰਜਿਸਟ੍ਰੇਸ਼ਨ ਪੂਰੀ ਕਰੋ। {{FormLink}}', 1);
END
GO
