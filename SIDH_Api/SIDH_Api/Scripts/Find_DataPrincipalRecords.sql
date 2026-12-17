/*
    Find_DataPrincipalRecords.sql   (READ-ONLY: it changes nothing)
    ------------------------------------------------------------------
    Used for rights requests (Docs/Compliance/SIDH-PRIV-03). Given the SIDH reference ID of ONE person,
    it shows where the Platform holds records about them and returns their form answers and campaign
    history. Set @Ref, run, and attach the output to the request record. The Platform does not hold the
    person's name or phone number; those stay in the SIDH source system and at the providers.

    Output holds personal data: store it in the restricted request folder, hand it only to the Client,
    and delete the working copy when the request is closed.
*/
SET NOCOUNT ON;
DECLARE @Ref NVARCHAR(100) = N'<<reference id>>';

PRINT '=== 1. Where records exist (row counts)';
SELECT 'CampaignRecipients' AS DataSet, COUNT(*) AS [Rows] FROM CampaignRecipients WHERE ReferenceId = @Ref
UNION ALL SELECT 'FormResponses', COUNT(*) FROM FormResponses WHERE ReferenceId = @Ref
UNION ALL SELECT 'FormResponseDetails', COUNT(*) FROM FormResponseDetails d JOIN FormResponses r ON r.ResponseId = d.ResponseId WHERE r.ReferenceId = @Ref
UNION ALL SELECT 'ResponseCorrections (changes made to their answers)', COUNT(*) FROM ResponseCorrections c JOIN FormResponses r ON r.ResponseId = c.ResponseId WHERE r.ReferenceId = @Ref
UNION ALL SELECT 'SMSLogs', COUNT(*) FROM SMSLogs WHERE ReferenceId = @Ref
UNION ALL SELECT 'WhatsAppLogs', COUNT(*) FROM WhatsAppLogs WHERE ReferenceId = @Ref
UNION ALL SELECT 'IVRSLogs', COUNT(*) FROM IVRSLogs WHERE ReferenceId = @Ref
UNION ALL SELECT 'DialerCalls (agents'' calls)', COUNT(*) FROM DialerCalls WHERE ReferenceId = @Ref
UNION ALL SELECT 'NumberFlags (number marked wrong)', COUNT(*) FROM NumberFlags WHERE ReferenceId = @Ref
UNION ALL SELECT 'CampaignSkips (campaigns that skipped them, and why)', COUNT(*) FROM CampaignSkips WHERE ReferenceId = @Ref
UNION ALL SELECT 'ConsentRecords', COUNT(*) FROM ConsentRecords WHERE ReferenceId = @Ref
UNION ALL SELECT 'AuditLogs (entity id mentions the reference)', COUNT(*) FROM AuditLogs WHERE EntityId LIKE N'%' + @Ref + N'%';

PRINT '=== 2. Form answers given by this person';
SELECT r.ResponseId, r.CampaignId, r.FormId, r.SubmittedDate, r.Channel, r.Disposition, r.Language, d.FieldName, d.FieldValue
FROM FormResponses r JOIN FormResponseDetails d ON d.ResponseId = r.ResponseId
WHERE r.ReferenceId = @Ref
ORDER BY r.ResponseId, d.FieldName;

PRINT '=== 3. Campaign history (what they were sent and whether they responded)';
SELECT CampaignId, Language, DeliveryStatus, FormSubmitted, SentDate, DeliveredDate, SubmittedDate
FROM CampaignRecipients WHERE ReferenceId = @Ref ORDER BY CampaignId;

PRINT '=== 3b. Consent history (when they agreed or withdrew, for what, and under which privacy notice)';
SELECT ConsentId, CampaignId, FormId, ResponseId, Event, Purpose, NoticeVersion, Method, Channel, RecordedAt
FROM ConsentRecords WHERE ReferenceId = @Ref ORDER BY ConsentId;
-- The same history, with a check that the record has not been altered, is available to the privacy administrator:
--   GET api/consent/<reference id>   (returns chainValid = true/false)

PRINT '=== 4. Message and call log entries (reference ID, provider ID, status, times only)';
SELECT 'SMS' AS Channel, CampaignId, MessageId AS ProviderId, DeliveryStatus AS [Status], SentDate AS [When] FROM SMSLogs WHERE ReferenceId = @Ref
UNION ALL SELECT 'WhatsApp', CampaignId, MessageId, DeliveryStatus, SentDate FROM WhatsAppLogs WHERE ReferenceId = @Ref
UNION ALL SELECT 'Call', CampaignId, CallId, CallStatus, StartedOn FROM IVRSLogs WHERE ReferenceId = @Ref
UNION ALL SELECT 'Agent call', CampaignId, CallId, COALESCE(Disposition, CallStatus), COALESCE(StartedOn, CreatedDate) FROM DialerCalls WHERE ReferenceId = @Ref
UNION ALL SELECT 'Number flag', CampaignId, CallId, Reason + CASE WHEN ClearedDate IS NULL THEN N' (active)' ELSE N' (cleared)' END, FlaggedDate FROM NumberFlags WHERE ReferenceId = @Ref
ORDER BY [When];
