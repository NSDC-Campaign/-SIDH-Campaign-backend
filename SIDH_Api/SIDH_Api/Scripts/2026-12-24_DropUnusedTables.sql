/*
    2026-12-24_DropUnusedTables.sql
    ------------------------------------------------------------------
    Removes two tables the application no longer uses:

      dbo.CandidateImport    candidates loaded from the client's Excel file, used until the NSDC API was ready. Names and
                             phone numbers in it are NOT encrypted. Candidates now come from dbo.NsdcCandidates.
      dbo.DashboardWidgets   a few old widget names that no screen reads.

    THIS CANNOT BE UNDONE: every row in both tables is deleted. Keep the client's Excel file somewhere safe if it may be
    needed again.

    RUN IT ONLY AFTER
      1. "Sync all states" has finished (Succeeded) on the Candidate data sync page;
      2. the App Service setting Sidh__Source is Nsdc, and campaigns show the right candidates;
      3. the API build without these tables is deployed.

    If dbo.CandidateImport holds rows and no full NSDC sync has succeeded, or if something else in the database uses either
    table, the script stops, says why, and changes nothing. It cannot see Sidh__Source, so check that yourself.
    Safe to run more than once.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF OBJECT_ID('dbo.CandidateImport', 'U') IS NULL AND OBJECT_ID('dbo.DashboardWidgets', 'U') IS NULL
BEGIN
    PRINT 'Neither table exists. Nothing to do.';
    RETURN;
END;

DECLARE @users TABLE (Name NVARCHAR(300) NOT NULL);
INSERT @users (Name)
SELECT OBJECT_SCHEMA_NAME(parent_object_id) + '.' + OBJECT_NAME(parent_object_id)
FROM sys.foreign_keys
WHERE referenced_object_id IN (OBJECT_ID('dbo.CandidateImport'), OBJECT_ID('dbo.DashboardWidgets'))
  AND parent_object_id <> referenced_object_id
UNION
SELECT OBJECT_SCHEMA_NAME(object_id) + '.' + OBJECT_NAME(object_id)
FROM sys.sql_modules
WHERE definition LIKE '%CandidateImport%' OR definition LIKE '%DashboardWidgets%';

IF EXISTS (SELECT 1 FROM @users)
BEGIN
    SELECT Name AS ObjectThatUsesATable FROM @users;
    RAISERROR('Something in the database still uses one of these tables (listed above). Nothing was changed.', 16, 1);
    RETURN;
END;

BEGIN TRANSACTION;

IF OBJECT_ID('dbo.CandidateImport', 'U') IS NOT NULL
BEGIN
    -- Locked while it is checked, so rows cannot arrive between the check and the removal.
    DECLARE @rows BIGINT = (SELECT COUNT_BIG(*) FROM dbo.CandidateImport WITH (TABLOCKX, HOLDLOCK));
    DECLARE @text NVARCHAR(20) = CONVERT(NVARCHAR(20), @rows);
    DECLARE @synced BIT = 0;

    -- A full sync has no states and no dates; its candidates must still be there.
    IF OBJECT_ID('dbo.NsdcSyncRuns', 'U') IS NOT NULL AND OBJECT_ID('dbo.NsdcCandidates', 'U') IS NOT NULL
        EXEC sp_executesql N'
            IF EXISTS (SELECT 1 FROM dbo.NsdcSyncRuns WHERE Status = N''Succeeded'' AND States IS NULL AND FromDate IS NULL)
               AND EXISTS (SELECT 1 FROM dbo.NsdcCandidates)
                SET @synced = 1;', N'@synced BIT OUTPUT', @synced = @synced OUTPUT;

    IF @rows > 0 AND @synced = 0
    BEGIN
        ROLLBACK TRANSACTION;
        RAISERROR('dbo.CandidateImport holds %s row(s) and no full NSDC sync has succeeded yet, so it was kept. Nothing was changed.', 16, 1, @text);
        RETURN;
    END;

    DROP TABLE dbo.CandidateImport;
    PRINT CONCAT('dbo.CandidateImport removed, with ', @rows, ' row(s).');
END;

IF OBJECT_ID('dbo.DashboardWidgets', 'U') IS NOT NULL
BEGIN
    DROP TABLE dbo.DashboardWidgets;
    PRINT 'dbo.DashboardWidgets removed.';
END;

COMMIT TRANSACTION;

PRINT 'Done.';
