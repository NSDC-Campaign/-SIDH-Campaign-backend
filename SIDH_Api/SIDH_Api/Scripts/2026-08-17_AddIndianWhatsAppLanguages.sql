/*
    2026-08-17  Additional Indian languages (WhatsApp-template-supported)
    ------------------------------------------------------------------
    Adds the remaining Indian languages that Meta actually supports for
    WhatsApp message templates, on top of what's already seeded
    (English/en, Hindi/hi, Tamil/ta, Telugu/te, Gujarati/gu, Marathi/mr).

    Codes verified against Meta's WhatsApp template language list — plain
    ISO 639-1 codes, not locale-suffixed (e.g. "pa", not "pa_IN").

    Deliberately NOT included: Odia and Assamese — as of this writing,
    neither is on Meta's supported template-language list, so a template
    submitted under either code would be rejected at Meta's end.

    Idempotent: safe to run repeatedly.
*/

IF NOT EXISTS (SELECT 1 FROM dbo.Languages WHERE LanguageCode = 'pa')
    INSERT INTO dbo.Languages (LanguageName, LanguageCode) VALUES ('Punjabi', 'pa');
GO

IF NOT EXISTS (SELECT 1 FROM dbo.Languages WHERE LanguageCode = 'bn')
    INSERT INTO dbo.Languages (LanguageName, LanguageCode) VALUES ('Bengali', 'bn');
GO

IF NOT EXISTS (SELECT 1 FROM dbo.Languages WHERE LanguageCode = 'kn')
    INSERT INTO dbo.Languages (LanguageName, LanguageCode) VALUES ('Kannada', 'kn');
GO

IF NOT EXISTS (SELECT 1 FROM dbo.Languages WHERE LanguageCode = 'ml')
    INSERT INTO dbo.Languages (LanguageName, LanguageCode) VALUES ('Malayalam', 'ml');
GO

IF NOT EXISTS (SELECT 1 FROM dbo.Languages WHERE LanguageCode = 'ur')
    INSERT INTO dbo.Languages (LanguageName, LanguageCode) VALUES ('Urdu', 'ur');
GO
