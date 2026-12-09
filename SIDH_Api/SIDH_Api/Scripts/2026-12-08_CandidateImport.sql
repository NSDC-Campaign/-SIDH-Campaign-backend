/*
    2026-12-08_CandidateImport.sql
    ------------------------------------------------------------------
    A table for candidate data supplied by the client as a file (Excel or CSV), so campaigns can run before the
    NSDC SIDH API is ready. The app reads it when the setting Sidh__Source is "Database".

    The columns have the NSDC API's own field names, so a file with the same column headers maps straight
    across in the SQL Server Import Wizard. Every column is text, so an import never fails on a type; the app
    cleans phone numbers, dates and state names when it reads them.

    Adds one new table and one index; no existing data changes. Safe to run more than once.

    LOADING A FILE (SSMS)
      1. Ask for the phone column formatted as Text in Excel (or the file saved as CSV), so numbers do not turn
         into 9.87E+09. The app also reads that form when all digits are present, and skips any it cannot read.
      2. Right-click the database > Tasks > Import Data. Source: Microsoft Excel (or Flat File for CSV).
         Destination: this database, table dbo.CandidateImport. Leave Id and ImportedAt unmapped.
         Map the file's "Preferred Language" column to preferred_language (the names differ, so pick it by hand).
      3. A full new list: run  TRUNCATE TABLE dbo.CandidateImport;  first. Only new candidates: just import;
         when the same candidate_id is loaded twice, the app uses the row loaded last.
      4. The app picks the data up within 15 minutes (Sidh__CacheSeconds), or at once after an API restart.
      5. Delete the file from your machine once it is loaded: it holds names and phone numbers.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.CandidateImport', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CandidateImport
    (
        Id                   BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_CandidateImport PRIMARY KEY,
        scheme_name          NVARCHAR(400) NULL,
        sub_scheme_name      NVARCHAR(400) NULL,
        training_type        NVARCHAR(400) NULL,
        tc_id                NVARCHAR(400) NULL,
        tp_id                NVARCHAR(400) NULL,
        tp_name              NVARCHAR(400) NULL,
        tc_name              NVARCHAR(400) NULL,
        tc_state             NVARCHAR(400) NULL,
        tc_district          NVARCHAR(400) NULL,
        tc_c_date            NVARCHAR(400) NULL,
        qp_code              NVARCHAR(400) NULL,
        sector_name          NVARCHAR(400) NULL,
        job_role             NVARCHAR(400) NULL,
        batch_id             NVARCHAR(400) NULL,
        track_batch          NVARCHAR(400) NULL,
        batch_start_date     NVARCHAR(400) NULL,
        batch_end_date       NVARCHAR(400) NULL,
        first_certified_date NVARCHAR(400) NULL,
        candidate_id         NVARCHAR(200) NULL,
        candidate_name       NVARCHAR(400) NULL,
        candidate_state      NVARCHAR(400) NULL,
        gender               NVARCHAR(400) NULL,
        phone                NVARCHAR(400) NULL,
        preferred_language   NVARCHAR(400) NULL,
        ImportedAt           DATETIME2 NOT NULL CONSTRAINT DF_CandidateImport_ImportedAt DEFAULT (SYSUTCDATETIME())
    );
    PRINT 'Created dbo.CandidateImport.';
END
ELSE
BEGIN
    PRINT 'dbo.CandidateImport already exists; nothing to do.';
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_CandidateImport_CandidateId' AND object_id = OBJECT_ID('dbo.CandidateImport'))
BEGIN
    CREATE INDEX IX_CandidateImport_CandidateId ON dbo.CandidateImport (candidate_id);
    PRINT 'Created IX_CandidateImport_CandidateId.';
END

/*
    CHECKS AFTER AN IMPORT (read only; no names or phone numbers shown)

    -- Rows, and rows the app will skip for having no candidate_id or no phone.
    SELECT COUNT(*) AS Rows,
           SUM(CASE WHEN NULLIF(LTRIM(RTRIM(candidate_id)), '') IS NULL THEN 1 ELSE 0 END) AS NoCandidateId,
           SUM(CASE WHEN NULLIF(LTRIM(RTRIM(phone)), '') IS NULL THEN 1 ELSE 0 END) AS NoPhone,
           COUNT(DISTINCT candidate_id) AS DistinctCandidateIds
    FROM dbo.CandidateImport;

    -- State names in the file that do not match the app's States list (these candidates get no state language
    -- and are left out of campaigns that target states). The app also reports these in its log.
    SELECT ci.candidate_state, COUNT(*) AS Candidates
    FROM dbo.CandidateImport ci
    LEFT JOIN dbo.States s ON s.StateName = LTRIM(RTRIM(ci.candidate_state)) AND s.IsActive = 1
    WHERE s.StateId IS NULL
    GROUP BY ci.candidate_state
    ORDER BY Candidates DESC;
*/
