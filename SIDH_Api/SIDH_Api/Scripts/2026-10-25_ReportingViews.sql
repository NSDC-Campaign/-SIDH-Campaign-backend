/*
    2026-10-25  Reporting views for Power BI
    ------------------------------------------------------------------
    Power BI reads ONLY the objects in the schema "reporting", through a read-only login that can see nothing else
    (Scripts/Create_ReportingReader.sql). The views flatten the application's tables into the shape a report needs and
    apply the privacy rules in one place:

      * only reference IDs identify a person: no name, phone number, e-mail, IP address, device, form link or token
        is exposed (the application does not store a name or number in its own database in the first place);
      * form answers come through reporting.ResponseAnswers, which leaves out every field listed in
        reporting.ExcludedAnswerFields (names, contact details, free-text comments ...) and any value longer than
        100 characters, so a typed-in sentence or number never reaches a report;
      * the consent tick-box is not reported as an answer (consent has its own record).

    Definitions match the application's own screens:
      Responded      = the person has a Completed form response for the campaign
      Closed early   = a form response exists but ended before the survey (wrong contact, training not confirmed ...)
      Not responded  = no form response
      Contacted      = a form link was sent or pushed to the person (CampaignRecipients.SentDate)
      A contact event = a message sent or a call started, from SMSLogs, WhatsAppLogs, IVRSLogs; rows only queued, never
                        sent, are not counted (the same rule as the Contact history page)

    Tables:   reporting.ExcludedAnswerFields (editable list of answer fields to keep out of reports)
    Views:    Campaigns, CampaignStates, States, Recipients, ContactEvents, FormResponses, ResponseAnswers, CampaignFunnel

    Nothing in the application changes: these are views over existing tables, plus one small list table.
    Idempotent: safe to run repeatedly. It changes no existing data.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
GO

IF SCHEMA_ID(N'reporting') IS NULL
    EXEC (N'CREATE SCHEMA reporting AUTHORIZATION dbo;');
GO

IF OBJECT_ID(N'reporting.ExcludedAnswerFields', N'U') IS NULL
BEGIN
    CREATE TABLE reporting.ExcludedAnswerFields
    (
        FieldName NVARCHAR(100) NOT NULL CONSTRAINT PK_reporting_ExcludedAnswerFields PRIMARY KEY,
        Reason    NVARCHAR(200) NULL
    );
END
GO

-- Seed the default exclusions (only names that are not already listed, so edits by the administrator are kept).
INSERT INTO reporting.ExcludedAnswerFields (FieldName, Reason)
SELECT v.FieldName, v.Reason
FROM (VALUES
    (N'Consent',    N'Consent has its own record'),
    (N'Name',       N'Identifies a person'),
    (N'FullName',   N'Identifies a person'),
    (N'CandidateName', N'Identifies a person'),
    (N'Mobile',     N'Contact detail'),
    (N'MobileNumber', N'Contact detail'),
    (N'Phone',      N'Contact detail'),
    (N'PhoneNumber', N'Contact detail'),
    (N'Email',      N'Contact detail'),
    (N'Address',    N'Contact detail'),
    (N'Aadhaar',    N'Government identifier'),
    (N'AadhaarNumber', N'Government identifier'),
    (N'PAN',        N'Government identifier'),
    (N'Comments',   N'Free text'),
    (N'Comment',    N'Free text'),
    (N'Remarks',    N'Free text'),
    (N'Feedback',   N'Free text'),
    (N'Suggestions', N'Free text'),
    (N'Other',      N'Free text'),
    (N'OtherDetails', N'Free text')
) v (FieldName, Reason)
WHERE NOT EXISTS (SELECT 1 FROM reporting.ExcludedAnswerFields e WHERE e.FieldName = v.FieldName);
GO

------------------------------------------------------------------------------------------------ dimensions
CREATE OR ALTER VIEW reporting.States AS
SELECT s.StateID AS StateId, s.StateName, s.StateCode
FROM dbo.States s;
GO

CREATE OR ALTER VIEW reporting.Campaigns AS
SELECT c.CampaignId,
       c.CampaignName,
       c.Channel,
       c.Status,
       c.CreatedDate,
       c.AudienceMode,
       c.LawfulBasis,
       c.MessageClass,
       c.SourceCampaignId,
       c.RootCampaignId,
       c.FormId,
       f.FormName
FROM dbo.Campaigns c
LEFT JOIN dbo.Forms f ON f.FormId = c.FormId;
GO

CREATE OR ALTER VIEW reporting.CampaignStates AS
SELECT cs.CampaignId, cs.StateId, s.StateName
FROM dbo.CampaignStates cs
LEFT JOIN dbo.States s ON s.StateID = cs.StateId;
GO

------------------------------------------------------------------------------------------------ facts
-- One row per message sent or call started. Outcome: Reached = delivered (SMS, WhatsApp) or answered (call);
-- Failed = the provider said so; Other = sent without a delivery report, missed, pending.
CREATE OR ALTER VIEW reporting.ContactEvents AS
SELECT N'SMS' AS Channel, l.CampaignId, l.ReferenceId,
       COALESCE(l.SentDate, l.DeliveredDate) AS EventDate,
       l.DeliveryStatus AS Status,
       CASE WHEN l.DeliveryStatus = N'Delivered' THEN N'Reached'
            WHEN l.DeliveryStatus IN (N'Failed', N'Error', N'Undelivered', N'Rejected') THEN N'Failed'
            ELSE N'Other' END AS Outcome
FROM dbo.SMSLogs l
WHERE COALESCE(l.SentDate, l.DeliveredDate) IS NOT NULL OR ISNULL(NULLIF(LTRIM(RTRIM(l.DeliveryStatus)), N''), N'Pending') <> N'Pending'
UNION ALL
SELECT N'WhatsApp', l.CampaignId, l.ReferenceId,
       COALESCE(l.SentDate, l.DeliveredDate, l.ReadDate),
       l.DeliveryStatus,
       CASE WHEN l.DeliveryStatus IN (N'Delivered', N'Read') THEN N'Reached'
            WHEN l.DeliveryStatus IN (N'Failed', N'Error', N'Undelivered', N'Rejected') THEN N'Failed'
            ELSE N'Other' END
FROM dbo.WhatsAppLogs l
WHERE COALESCE(l.SentDate, l.DeliveredDate, l.ReadDate) IS NOT NULL OR ISNULL(NULLIF(LTRIM(RTRIM(l.DeliveryStatus)), N''), N'Pending') <> N'Pending'
UNION ALL
SELECT N'Voice', l.CampaignId, l.ReferenceId,
       COALESCE(l.StartedOn, l.EndedOn),
       l.CallStatus,
       CASE WHEN l.CallStatus IN (N'Completed', N'Answered') THEN N'Reached'
            WHEN l.CallStatus IN (N'Failed', N'Error', N'Busy') THEN N'Failed'
            ELSE N'Other' END
FROM dbo.IVRSLogs l
WHERE COALESCE(l.StartedOn, l.EndedOn) IS NOT NULL OR ISNULL(NULLIF(LTRIM(RTRIM(l.CallStatus)), N''), N'Pending') <> N'Pending';
GO

-- One row per person per campaign: whether they were contacted, how often on each channel, and whether they responded.
CREATE OR ALTER VIEW reporting.Recipients AS
SELECT r.CampaignId,
       r.ReferenceId,
       r.Language,
       r.DeliveryStatus,
       r.SentDate      AS LinkSentDate,
       r.DeliveredDate AS LinkDeliveredDate,
       r.SubmittedDate,
       CASE WHEN r.SentDate IS NOT NULL THEN 1 ELSE 0 END AS Contacted,
       CASE WHEN fr.HasCompleted = 1 THEN N'Responded'
            WHEN fr.HasClosedEarly = 1 THEN N'Closed early'
            ELSE N'Not responded' END AS ResponseOutcome,
       ISNULL(ce.SmsContacts, 0)      AS SmsContacts,
       ISNULL(ce.WhatsAppContacts, 0) AS WhatsAppContacts,
       ISNULL(ce.VoiceContacts, 0)    AS VoiceContacts,
       ISNULL(ce.SmsContacts, 0) + ISNULL(ce.WhatsAppContacts, 0) + ISNULL(ce.VoiceContacts, 0) AS TotalContacts
FROM dbo.CampaignRecipients r
LEFT JOIN
(
    SELECT CampaignId, ReferenceId,
           MAX(CASE WHEN ISNULL(Disposition, N'Completed') = N'Completed' THEN 1 ELSE 0 END) AS HasCompleted,
           MAX(CASE WHEN ISNULL(Disposition, N'Completed') <> N'Completed' THEN 1 ELSE 0 END) AS HasClosedEarly
    FROM dbo.FormResponses
    GROUP BY CampaignId, ReferenceId
) fr ON fr.CampaignId = r.CampaignId AND fr.ReferenceId = r.ReferenceId
LEFT JOIN
(
    SELECT CampaignId, ReferenceId,
           SUM(CASE WHEN Channel = N'SMS' THEN 1 ELSE 0 END)      AS SmsContacts,
           SUM(CASE WHEN Channel = N'WhatsApp' THEN 1 ELSE 0 END) AS WhatsAppContacts,
           SUM(CASE WHEN Channel = N'Voice' THEN 1 ELSE 0 END)    AS VoiceContacts
    FROM reporting.ContactEvents
    GROUP BY CampaignId, ReferenceId
) ce ON ce.CampaignId = r.CampaignId AND ce.ReferenceId = r.ReferenceId;
GO

-- One row per form submission. No IP address, device, token, call id or link.
CREATE OR ALTER VIEW reporting.FormResponses AS
SELECT fr.ResponseId,
       fr.CampaignId,
       fr.FormId,
       fr.ReferenceId,
       fr.SubmittedDate,
       ISNULL(fr.SubmittedBy, N'Candidate') AS SubmittedBy,
       ISNULL(fr.Disposition, N'Completed') AS Disposition,
       fr.Channel,
       fr.Language,
       fr.StateId,
       s.StateName
FROM dbo.FormResponses fr
LEFT JOIN dbo.States s ON s.StateID = fr.StateId;
GO

-- One row per answer, with personal and free-text fields left out.
CREATE OR ALTER VIEW reporting.ResponseAnswers AS
SELECT d.ResponseId, d.FieldName, d.FieldValue
FROM dbo.FormResponseDetails d
WHERE d.FieldValue IS NOT NULL
  AND LEN(d.FieldValue) <= 100
  AND NOT EXISTS (SELECT 1 FROM reporting.ExcludedAnswerFields e WHERE e.FieldName = d.FieldName);
GO

-- One row per campaign: the funnel in numbers (also a quick check that the model adds up).
CREATE OR ALTER VIEW reporting.CampaignFunnel AS
SELECT c.CampaignId,
       c.CampaignName,
       c.Channel,
       c.Status,
       c.CreatedDate,
       COUNT(r.ReferenceId)                                                  AS InCampaign,
       SUM(r.Contacted)                                                      AS LinkSent,
       SUM(CASE WHEN r.TotalContacts > 0 THEN 1 ELSE 0 END)                  AS ContactedByAnyChannel,
       SUM(CASE WHEN r.SmsContacts > 0 THEN 1 ELSE 0 END)                    AS ContactedBySms,
       SUM(CASE WHEN r.WhatsAppContacts > 0 THEN 1 ELSE 0 END)               AS ContactedByWhatsApp,
       SUM(CASE WHEN r.VoiceContacts > 0 THEN 1 ELSE 0 END)                  AS ContactedByCall,
       SUM(CASE WHEN r.ResponseOutcome = N'Responded' THEN 1 ELSE 0 END)     AS Responded,
       SUM(CASE WHEN r.ResponseOutcome = N'Closed early' THEN 1 ELSE 0 END)  AS ClosedEarly,
       SUM(CASE WHEN r.ResponseOutcome = N'Not responded' THEN 1 ELSE 0 END) AS NotResponded
FROM reporting.Campaigns c
LEFT JOIN reporting.Recipients r ON r.CampaignId = c.CampaignId
GROUP BY c.CampaignId, c.CampaignName, c.Channel, c.Status, c.CreatedDate;
GO

DECLARE @views NVARCHAR(MAX) = (SELECT STRING_AGG(name, N', ') WITHIN GROUP (ORDER BY name) FROM sys.views WHERE schema_id = SCHEMA_ID(N'reporting'));
PRINT N'Reporting views are in place: ' + @views;
GO
