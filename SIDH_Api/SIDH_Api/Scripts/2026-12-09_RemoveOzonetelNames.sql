/*
    2026-12-09_RemoveOzonetelNames.sql
    ------------------------------------------------------------------
    Ozonetel is no longer used: the call dialer is Tata Smartflo. This script removes the Ozonetel names from the
    database. No data is lost.

      1. Table dbo.OzonetelUploads            -> dbo.DialerUploads (its keys, defaults and indexes renamed to match)
      2. Column Campaigns.OzonetelCampaignName   -> DialerCampaignName
      3. Column DialerUploads.OzonetelCampaignName -> DialerCampaignName
      4. Saved value FormResponses.SubmittedBy 'OzonetelAgent' -> 'Agent' (forms filled in by a call-centre agent)

    Each step runs only if it is still needed, so the script is safe to run more than once.

    Run it at the same time as you deploy the API and SPA builds that use the new names:
      stop the App Service (or use a quiet hour), run this script, deploy the API and the SPA, start the App Service.
    Until both are done, pushing to the dialer and opening a campaign fail.

    If a view, procedure or function of yours still names OzonetelUploads or OzonetelCampaignName, the script stops
    before changing anything and lists it, because a rename does not update such objects.

    On a brand-new database, run it after 2026-08-21_OzonetelIntegration.sql and 2026-08-19_FormResponseSubmittedBy.sql.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.OzonetelUploads', 'U') IS NOT NULL AND OBJECT_ID('dbo.DialerUploads', 'U') IS NOT NULL
BEGIN
    RAISERROR('Both dbo.OzonetelUploads and dbo.DialerUploads exist. Check which one holds the data before going on. Nothing was changed.', 16, 1);
    RETURN;
END;

-- Objects that name the old table or column would break after the rename.
IF EXISTS (SELECT 1 FROM sys.sql_modules
           WHERE definition LIKE '%OzonetelUploads%' OR definition LIKE '%OzonetelCampaignName%')
BEGIN
    SELECT OBJECT_SCHEMA_NAME(object_id) + '.' + OBJECT_NAME(object_id) AS ObjectThatUsesAnOldName
    FROM sys.sql_modules
    WHERE definition LIKE '%OzonetelUploads%' OR definition LIKE '%OzonetelCampaignName%';
    RAISERROR('Some views, procedures or functions use an old Ozonetel name (listed above). Update them first. Nothing was changed.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

------------------------------------------------------------------- 1. Table, keys, defaults, indexes
IF OBJECT_ID('dbo.OzonetelUploads', 'U') IS NOT NULL
    EXEC sp_rename 'dbo.OzonetelUploads', 'DialerUploads';

IF OBJECT_ID('dbo.PK_OzonetelUploads') IS NOT NULL
    EXEC sp_rename 'dbo.PK_OzonetelUploads', 'PK_DialerUploads', 'OBJECT';
IF OBJECT_ID('dbo.FK_OzonetelUploads_Campaigns') IS NOT NULL
    EXEC sp_rename 'dbo.FK_OzonetelUploads_Campaigns', 'FK_DialerUploads_Campaigns', 'OBJECT';
IF OBJECT_ID('dbo.DF_OzonetelUploads_Status') IS NOT NULL
    EXEC sp_rename 'dbo.DF_OzonetelUploads_Status', 'DF_DialerUploads_Status', 'OBJECT';
IF OBJECT_ID('dbo.DF_OzonetelUploads_TotalRows') IS NOT NULL
    EXEC sp_rename 'dbo.DF_OzonetelUploads_TotalRows', 'DF_DialerUploads_TotalRows', 'OBJECT';
IF OBJECT_ID('dbo.DF_OzonetelUploads_CreatedDate') IS NOT NULL
    EXEC sp_rename 'dbo.DF_OzonetelUploads_CreatedDate', 'DF_DialerUploads_CreatedDate', 'OBJECT';

IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_OzonetelUploads_TransactionId' AND object_id = OBJECT_ID('dbo.DialerUploads'))
    EXEC sp_rename 'dbo.DialerUploads.IX_OzonetelUploads_TransactionId', 'IX_DialerUploads_TransactionId', 'INDEX';
IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_OzonetelUploads_Campaign_Created' AND object_id = OBJECT_ID('dbo.DialerUploads'))
    EXEC sp_rename 'dbo.DialerUploads.IX_OzonetelUploads_Campaign_Created', 'IX_DialerUploads_Campaign_Created', 'INDEX';

------------------------------------------------------------------- 2 and 3. Columns
IF COL_LENGTH('dbo.Campaigns', 'OzonetelCampaignName') IS NOT NULL
   AND COL_LENGTH('dbo.Campaigns', 'DialerCampaignName') IS NULL
    EXEC sp_rename 'dbo.Campaigns.OzonetelCampaignName', 'DialerCampaignName', 'COLUMN';

IF COL_LENGTH('dbo.DialerUploads', 'OzonetelCampaignName') IS NOT NULL
   AND COL_LENGTH('dbo.DialerUploads', 'DialerCampaignName') IS NULL
    EXEC sp_rename 'dbo.DialerUploads.OzonetelCampaignName', 'DialerCampaignName', 'COLUMN';

------------------------------------------------------------------- 4. Saved value
UPDATE dbo.FormResponses SET SubmittedBy = 'Agent' WHERE SubmittedBy = 'OzonetelAgent';
PRINT CONCAT('FormResponses changed from OzonetelAgent to Agent: ', @@ROWCOUNT);

COMMIT TRANSACTION;

------------------------------------------------------------------- Check
SELECT 'Table' AS Kind, name AS Name FROM sys.tables WHERE object_id = OBJECT_ID('dbo.DialerUploads')
UNION ALL
SELECT 'Constraint', name FROM sys.objects WHERE parent_object_id = OBJECT_ID('dbo.DialerUploads')
UNION ALL
SELECT 'Index', name FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.DialerUploads') AND name IS NOT NULL
UNION ALL
SELECT 'Column', OBJECT_NAME(object_id) + '.' + name FROM sys.columns
WHERE name IN ('DialerCampaignName', 'OzonetelCampaignName') AND object_id IN (OBJECT_ID('dbo.Campaigns'), OBJECT_ID('dbo.DialerUploads'));

SELECT SubmittedBy, COUNT(*) AS Responses FROM dbo.FormResponses GROUP BY SubmittedBy;
