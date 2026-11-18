/*
    MSG91 dynamic SMS template registration.

    Adds the columns that link a local SMS template to its MSG91/DLT registration:
    the returned MSG91 template (flow) id used when sending, the DLT-approved
    template id, the sender/header id, and the review status.

    Database-first project (no EF migrations) — run once. Idempotent.
*/

IF COL_LENGTH('dbo.SMSTemplateMaster', 'Msg91TemplateId') IS NULL
    ALTER TABLE dbo.SMSTemplateMaster ADD Msg91TemplateId NVARCHAR(100) NULL;
GO

IF COL_LENGTH('dbo.SMSTemplateMaster', 'DltTemplateId') IS NULL
    ALTER TABLE dbo.SMSTemplateMaster ADD DltTemplateId NVARCHAR(100) NULL;
GO

IF COL_LENGTH('dbo.SMSTemplateMaster', 'SenderId') IS NULL
    ALTER TABLE dbo.SMSTemplateMaster ADD SenderId NVARCHAR(20) NULL;
GO

IF COL_LENGTH('dbo.SMSTemplateMaster', 'Msg91Status') IS NULL
    ALTER TABLE dbo.SMSTemplateMaster ADD Msg91Status NVARCHAR(30) NULL;
GO
