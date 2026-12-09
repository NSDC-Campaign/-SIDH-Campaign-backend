/*
    2026-12-03_SmsTemplateProviderName.sql
    ------------------------------------------------------------------
    Tata Tele SMS sends DLT templates by name. Each language of an SMS template is a separate DLT template,
    so each language row gets the name it has in the Tata Tele SMS Template Manager.

    Adds one nullable column; no existing data changes. Safe to run more than once.
    Run it BEFORE deploying the API build that contains the Tata Tele SMS provider: that build reads this
    column, and SMS template screens and SMS sending fail with "Invalid column name" until it exists.
*/
SET NOCOUNT ON;

IF COL_LENGTH('dbo.SMSTemplateLanguage', 'ProviderTemplateName') IS NULL
BEGIN
    ALTER TABLE dbo.SMSTemplateLanguage ADD ProviderTemplateName NVARCHAR(100) NULL;
    PRINT 'Added SMSTemplateLanguage.ProviderTemplateName.';
END
ELSE
BEGIN
    PRINT 'SMSTemplateLanguage.ProviderTemplateName already exists; nothing to do.';
END
