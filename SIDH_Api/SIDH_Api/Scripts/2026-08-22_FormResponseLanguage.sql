/*
    2026-08-22  Language captured at form submission
    ------------------------------------------------------------------
    Records the language the form was actually filled in. The candidate
    form offers a language switcher, so this can differ from the language
    the original message was sent in (CampaignRecipients.Language):
    a candidate reached in Hindi may still answer in English.

    Existing rows are backfilled from the recipient's send-time language
    where one is known — the best available approximation for submissions
    made before this was captured.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.FormResponses', 'Language') IS NULL
BEGIN
    ALTER TABLE dbo.FormResponses ADD Language NVARCHAR(10) NULL;
END
GO

UPDATE fr
SET fr.Language = cr.Language
FROM dbo.FormResponses fr
INNER JOIN dbo.CampaignRecipients cr
    ON cr.CampaignId = fr.CampaignId
   AND cr.ReferenceId = fr.ReferenceId
WHERE fr.Language IS NULL
  AND cr.Language IS NOT NULL;
GO
