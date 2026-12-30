/*
    2026-12-29_DropMsg91Columns.sql
    ------------------------------------------------------------------
    MSG91 is no longer used and its code is removed. This drops the two columns that only MSG91 used:
    dbo.SMSTemplateMaster.Msg91TemplateId and dbo.SMSTemplateMaster.Msg91Status.
    The templates themselves, their languages and their DLT template IDs are not touched.

    RUN IT ONLY AFTER the API build without MSG91 is deployed: the older build reads these columns, and the SMS
    templates page fails without them. The new build works with or without them, so there is no hurry.

    Safe to run more than once.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF COL_LENGTH('dbo.SMSTemplateMaster', 'Msg91TemplateId') IS NOT NULL
BEGIN
    ALTER TABLE dbo.SMSTemplateMaster DROP COLUMN Msg91TemplateId;
    PRINT 'Dropped dbo.SMSTemplateMaster.Msg91TemplateId.';
END
ELSE
    PRINT 'dbo.SMSTemplateMaster.Msg91TemplateId does not exist. Nothing to do.';

IF COL_LENGTH('dbo.SMSTemplateMaster', 'Msg91Status') IS NOT NULL
BEGIN
    ALTER TABLE dbo.SMSTemplateMaster DROP COLUMN Msg91Status;
    PRINT 'Dropped dbo.SMSTemplateMaster.Msg91Status.';
END
ELSE
    PRINT 'dbo.SMSTemplateMaster.Msg91Status does not exist. Nothing to do.';
