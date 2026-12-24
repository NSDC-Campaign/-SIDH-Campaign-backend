/*
    2026-12-24_DropFormFields.sql
    ------------------------------------------------------------------
    Removes the unused table dbo.FormFields. A form's questions come from its HTML file and the answers are saved in
    dbo.FormResponses and dbo.FormResponseDetails, so nothing ever filled this table. Those tables are not touched.

    RUN IT ONLY AFTER the API build without FormFields is deployed: the older build counts its rows for the dashboard,
    and the dashboard's form figures fail once the table is gone.

    The table is removed only if it is empty and nothing else in the database uses it. Otherwise the script stops, says
    why, and changes nothing. Safe to run more than once.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.FormFields', 'U') IS NULL
BEGIN
    PRINT 'dbo.FormFields does not exist. Nothing to do.';
    RETURN;
END;

IF EXISTS (SELECT 1 FROM sys.foreign_keys
           WHERE referenced_object_id = OBJECT_ID('dbo.FormFields') AND parent_object_id <> OBJECT_ID('dbo.FormFields'))
   OR EXISTS (SELECT 1 FROM sys.sql_modules WHERE definition LIKE '%FormFields%')
BEGIN
    SELECT OBJECT_SCHEMA_NAME(parent_object_id) + '.' + OBJECT_NAME(parent_object_id) AS ObjectThatUsesFormFields
    FROM sys.foreign_keys
    WHERE referenced_object_id = OBJECT_ID('dbo.FormFields') AND parent_object_id <> OBJECT_ID('dbo.FormFields')
    UNION
    SELECT OBJECT_SCHEMA_NAME(object_id) + '.' + OBJECT_NAME(object_id)
    FROM sys.sql_modules WHERE definition LIKE '%FormFields%';
    RAISERROR('Something in the database still uses dbo.FormFields (listed above). Nothing was changed.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

-- Locked while it is checked, so a row cannot arrive between the check and the removal.
DECLARE @rows BIGINT = (SELECT COUNT_BIG(*) FROM dbo.FormFields WITH (TABLOCKX, HOLDLOCK));
IF @rows > 0
BEGIN
    ROLLBACK TRANSACTION;
    DECLARE @text NVARCHAR(20) = CONVERT(NVARCHAR(20), @rows);
    RAISERROR('dbo.FormFields holds %s row(s), so it was kept. Nothing was changed.', 16, 1, @text);
    RETURN;
END;

DROP TABLE dbo.FormFields;

COMMIT TRANSACTION;

PRINT 'dbo.FormFields removed.';
