/*
    2026-12-09_CampaignLanguages.sql
    ------------------------------------------------------------------
    Campaigns can target languages as well as states.

      1. dbo.CandidateImport, where it still exists (2026-12-24_DropUnusedTables.sql removes it), gets a
         preferred_language column, for the "Preferred Language" column of the client's Excel file. A candidate's language is their preferred language, else their state's language (see
         2026-12-09_StateLanguages.sql), else English.
      2. A new table dbo.CampaignLanguages holds each campaign's target languages, like dbo.CampaignStates holds
         its target states. No languages on a campaign = any language.
      3. Odia (or) and Assamese (as) are added to dbo.Languages if missing, so they can be picked.

    Adds one column (empty), one table and up to two language rows; no existing data changes.
    Safe to run more than once. Run it BEFORE deploying the API that uses it.
*/
SET NOCOUNT ON;

IF OBJECT_ID('dbo.CandidateImport', 'U') IS NOT NULL AND COL_LENGTH('dbo.CandidateImport', 'preferred_language') IS NULL
BEGIN
    ALTER TABLE dbo.CandidateImport ADD preferred_language NVARCHAR(400) NULL;
    PRINT 'Added dbo.CandidateImport.preferred_language.';
END

IF OBJECT_ID('dbo.CampaignLanguages', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.CampaignLanguages
    (
        CampaignId   INT NOT NULL,
        LanguageCode NVARCHAR(10) NOT NULL,
        CONSTRAINT PK_CampaignLanguages PRIMARY KEY (CampaignId, LanguageCode),
        CONSTRAINT FK_CampaignLanguages_Campaigns FOREIGN KEY (CampaignId)
            REFERENCES dbo.Campaigns (CampaignId) ON DELETE CASCADE
    );
    PRINT 'Created dbo.CampaignLanguages.';
END

IF NOT EXISTS (SELECT 1 FROM dbo.Languages WHERE LanguageCode = 'or')
BEGIN
    INSERT INTO dbo.Languages (LanguageName, LanguageCode) VALUES ('Odia', 'or');
    PRINT 'Added Odia.';
END

IF NOT EXISTS (SELECT 1 FROM dbo.Languages WHERE LanguageCode = 'as')
BEGIN
    INSERT INTO dbo.Languages (LanguageName, LanguageCode) VALUES ('Assamese', 'as');
    PRINT 'Added Assamese.';
END

/*
    CHECK (read only): the languages that can be picked.
    SELECT LanguageCode, LanguageName FROM dbo.Languages ORDER BY LanguageName;
*/
