/*
    Monthly_PrivacyKpiReport.sql   (READ-ONLY: it changes nothing)
    ------------------------------------------------------------------
    The figures the Platform can produce by itself for the monthly privacy KPI/KRI report
    (Docs/Compliance/SIDH-PRIV-06). Set @From and @To (the month, @To exclusive) and run on production.
    Items that need people (rights requests, incidents, risk register, patching) are filled in from their
    own registers; they are listed in the report template.

    Output has counts only: no names, no candidate data.
*/
SET NOCOUNT ON;
DECLARE @From DATETIME2 = DATEFROMPARTS(YEAR(DATEADD(MONTH, -1, SYSUTCDATETIME())), MONTH(DATEADD(MONTH, -1, SYSUTCDATETIME())), 1);  -- first day of last month
DECLARE @To   DATETIME2 = DATEADD(MONTH, 1, @From);                                                                                     -- first day of this month
DECLARE @RetentionMonths INT = 24;       -- the approved retention for campaign data (SIDH-PRIV-02); change when the Client decides

PRINT '=== Reporting period';
SELECT @From AS PeriodStart, @To AS PeriodEndExclusive;

PRINT '=== K1. Sign-in security events (key risk indicators)';
SELECT Action, COUNT(*) AS Events, COUNT(DISTINCT UserId) AS Users
FROM AuditLogs
WHERE CreatedDate >= @From AND CreatedDate < @To
  AND Action IN ('LoginFailed','LoginLocked','AccountLocked','LoginBlocked','MfaDisableFailed','TokenRefreshBlocked',
                 'PasswordChangeFailed','PasswordResetRequested','PasswordReset','PasswordResetEmailFailed','MfaRecoveryCodeUsed')
GROUP BY Action ORDER BY Action;

PRINT '=== K2. Two-step verification coverage of administrators';
SELECT COUNT(*) AS ActiveAdministrators,
       SUM(CASE WHEN u.MfaEnabled = 1 THEN 1 ELSE 0 END) AS Enrolled,
       CAST(100.0 * SUM(CASE WHEN u.MfaEnabled = 1 THEN 1 ELSE 0 END) / NULLIF(COUNT(*), 0) AS DECIMAL(5,1)) AS PercentEnrolled
FROM Users u
WHERE u.IsActive = 1
  AND EXISTS (SELECT 1 FROM UserRoles ur JOIN Roles r ON r.RoleId = ur.RoleId
              WHERE ur.UserId = u.UserId AND r.RoleName IN (N'Super Admin', N'Admin'));

PRINT '=== K3. Views of personal-data lists (accountability)';
SELECT Action, COUNT(*) AS Views, COUNT(DISTINCT UserId) AS Users
FROM AuditLogs
WHERE CreatedDate >= @From AND CreatedDate < @To
  AND Action IN ('ViewCandidateDirectory','ViewFormResponses','ViewCampaignRecipients')
GROUP BY Action ORDER BY Action;

PRINT '=== K4. Activity that sends or changes data';
SELECT Action, COUNT(*) AS Events
FROM AuditLogs
WHERE CreatedDate >= @From AND CreatedDate < @To
  AND Action IN ('CreateCampaign','UpdateCampaign','DeleteCampaign','ExecuteCampaign','GenerateFormLinks','PushCampaignToOzonetel','PushCampaignToDialer',
                 'UploadForm','UpdateForm','DeleteForm','SendSms','SendBulkSms','SendWhatsApp')
GROUP BY Action ORDER BY Action;

PRINT '=== K5. Volume: form submissions in the period';
SELECT COUNT(*) AS Submissions,
       SUM(CASE WHEN SubmittedBy IN ('Agent', 'OzonetelAgent') THEN 1 ELSE 0 END) AS ByAgent,
       SUM(CASE WHEN SubmittedBy = 'Candidate' THEN 1 ELSE 0 END) AS ByCandidate
FROM FormResponses WHERE SubmittedDate >= @From AND SubmittedDate < @To;

PRINT '=== K6. Retention backlog (key risk indicator): records older than the approved period, not yet purged';
SELECT 'FormResponses' AS DataSet, COUNT(*) AS PastRetention, MIN(SubmittedDate) AS OldestRecord FROM FormResponses WHERE SubmittedDate < DATEADD(MONTH, -@RetentionMonths, SYSUTCDATETIME())
UNION ALL SELECT 'CampaignRecipients', COUNT(*), MIN(SentDate) FROM CampaignRecipients WHERE SentDate < DATEADD(MONTH, -@RetentionMonths, SYSUTCDATETIME())
UNION ALL SELECT 'AuditLogs', COUNT(*), MIN(CreatedDate) FROM AuditLogs WHERE CreatedDate < DATEADD(MONTH, -@RetentionMonths, SYSUTCDATETIME());

PRINT '=== K8. Campaigns that have not stated their lawful basis, and marketing campaigns (should be 0 and few)';
SELECT COUNT(*) AS Campaigns,
       SUM(CASE WHEN LawfulBasis = N'NotStated' THEN 1 ELSE 0 END) AS BasisNotStated,
       SUM(CASE WHEN MessageClass = N'Marketing' THEN 1 ELSE 0 END) AS Marketing,
       SUM(CASE WHEN MessageClass = N'Marketing' AND LawfulBasis <> N'Consent' THEN 1 ELSE 0 END) AS MarketingWithoutConsentBasis
FROM Campaigns WHERE Status NOT IN (N'Cancelled');

PRINT '=== K7. Audit trail health: events written in the period, and share that carry an IP address';
SELECT COUNT(*) AS Events,
       CAST(100.0 * SUM(CASE WHEN IpAddress IS NOT NULL THEN 1 ELSE 0 END) / NULLIF(COUNT(*), 0) AS DECIMAL(5,1)) AS PercentWithIp
FROM AuditLogs WHERE CreatedDate >= @From AND CreatedDate < @To;
