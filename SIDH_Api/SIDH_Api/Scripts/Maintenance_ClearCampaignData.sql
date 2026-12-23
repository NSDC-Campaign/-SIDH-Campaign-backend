/*
    Maintenance — clear all campaign and dashboard data
    ==================================================================
    NOT a migration. This is an operator tool, deliberately kept out of the
    dated migration sequence so it is never run as part of a deployment.

    ------------------------------------------------------------------
    READ THIS FIRST

    appsettings.json currently points DefaultConnection at

        tcp:sidh-server.database.windows.net  →  sidh-database

    which is the shared Azure database, NOT localdb. Check which server your
    session is connected to before running anything below.

    ------------------------------------------------------------------
    HOW TO RUN

    It runs in PREVIEW mode by default: it counts what it would delete, then
    rolls back and changes nothing. Read the numbers, and only then set

        SET @Commit = 1;

    to make it permanent. There is no undo once committed.

    ------------------------------------------------------------------
    WHAT IT DELETES                     WHAT IT KEEPS

      Campaigns, CampaignStates           Forms + FormFields (your uploaded forms)
      CampaignRecipients                  SMSTemplateMaster + languages
      FormResponses + details             Users, Roles, Permissions
        + ResponseCorrections             States, Languages
      ConsentRecords                      CommunicationProviders, Settings
      SMSLogs, WhatsAppLogs               Refreshtoken (nobody is logged out)
      IVRSLogs, DialerCalls               AuditLogs for users/forms/templates
      NumberFlags (wrong numbers)         DeletionLogs (retention/erasure history)
      DialerUploads (dialer pushes)       ContactSuppressions, unless asked (below)
      CampaignRuns + CampaignSmsFiles
      Lifted legal holds on campaigns
      AuditLogs for campaign activity

    The do-not-contact list is kept by default: it records what real people
    asked for. Set @AlsoClearDoNotContact = 1 only on a test database.

    The script refuses to run while any legal hold is active: a hold means the
    data must not be deleted.

    Audit rows are filtered rather than emptied: the dashboard's activity feed
    and campaign history read this table, but so does the security trail the
    assessment asked for. Logins, password changes and user administration are
    preserved; only campaign-related entries go.
*/

SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;   -- NumberFlags and ContactSuppressions have filtered indexes

DECLARE @Commit BIT = 0;                 -- <<< set to 1 to actually delete
DECLARE @AlsoClearDoNotContact BIT = 0;  -- <<< 1 also empties the do-not-contact list (test databases only)

IF EXISTS (SELECT 1 FROM dbo.LegalHolds WHERE LiftedDate IS NULL)
BEGIN
    RAISERROR (N'A legal hold is active, so nothing was deleted. Lift the hold (with the Client''s authority) first.', 16, 1);
    RETURN;
END

BEGIN TRANSACTION;

-- Before ----------------------------------------------------------------
SELECT 'BEFORE' AS Stage,
       (SELECT COUNT(*) FROM dbo.Campaigns)            AS Campaigns,
       (SELECT COUNT(*) FROM dbo.CampaignRecipients)   AS Recipients,
       (SELECT COUNT(*) FROM dbo.FormResponses)        AS FormResponses,
       (SELECT COUNT(*) FROM dbo.FormResponseDetails)  AS ResponseDetails,
       (SELECT COUNT(*) FROM dbo.ResponseCorrections)  AS Corrections,
       (SELECT COUNT(*) FROM dbo.ConsentRecords)       AS ConsentRecords,
       (SELECT COUNT(*) FROM dbo.SMSLogs)              AS SmsLogs,
       (SELECT COUNT(*) FROM dbo.WhatsAppLogs)         AS WhatsAppLogs,
       (SELECT COUNT(*) FROM dbo.IVRSLogs)             AS IvrsLogs,
       (SELECT COUNT(*) FROM dbo.DialerCalls)          AS DialerCalls,
       (SELECT COUNT(*) FROM dbo.NumberFlags)          AS NumberFlags,
       (SELECT COUNT(*) FROM dbo.DialerUploads)      AS DialerUploads,
       (SELECT COUNT(*) FROM dbo.ContactSuppressions)  AS DoNotContact,
       (SELECT COUNT(*) FROM dbo.Forms)                AS Forms_Kept,
       (SELECT COUNT(*) FROM dbo.AuditLogs)            AS AuditLogs;

-- Children first, deepest first -----------------------------------------
-- Consent records are append-only (a trigger refuses deletes). The trigger lets
-- a delete through only when this session flag is set, as the Platform's own
-- erasure does; it is cleared again straight after.
EXEC sys.sp_set_session_context @key = N'consent_delete', @value = 1;
DELETE FROM dbo.ConsentRecords;
EXEC sys.sp_set_session_context @key = N'consent_delete', @value = NULL;

-- FormResponseDetails and ResponseCorrections hang off FormResponses (cascade),
-- which hangs off Campaigns.
DELETE FROM dbo.ResponseCorrections;
DELETE FROM dbo.FormResponseDetails;
DELETE FROM dbo.FormResponses;

DELETE FROM dbo.CampaignRecipients;
DELETE FROM dbo.CampaignStates;
DELETE FROM dbo.DialerUploads;
DELETE FROM dbo.SMSLogs;
DELETE FROM dbo.WhatsAppLogs;
DELETE FROM dbo.IVRSLogs;
DELETE FROM dbo.DialerCalls;
DELETE FROM dbo.NumberFlags;
IF OBJECT_ID('dbo.FormOpens', 'U') IS NOT NULL DELETE FROM dbo.FormOpens;   -- link opens by device (2026-12-09)
IF OBJECT_ID('dbo.CampaignSkips', 'U') IS NOT NULL DELETE FROM dbo.CampaignSkips;   -- skipped candidates (2026-12-16)
DELETE FROM dbo.LegalHolds WHERE CampaignId IS NOT NULL;   -- only lifted ones can exist here (checked above)

IF @AlsoClearDoNotContact = 1
    DELETE FROM dbo.ContactSuppressions;

-- Campaigns reference THEMSELVES through FK_Campaigns_SourceCampaign (a
-- follow-up points at the campaign it follows). Break those links before the
-- delete, or a campaign that is still referenced by another cannot go.
IF OBJECT_ID('dbo.CampaignRuns', 'U') IS NOT NULL DELETE FROM dbo.CampaignRuns;   -- background sends and their SMS files (CampaignSmsFiles, cascade)
UPDATE dbo.Campaigns
SET SourceCampaignId = NULL,
    RootCampaignId   = NULL;

DELETE FROM dbo.Campaigns;

-- Campaign activity only. Login, user-administration and form entries stay, so
-- the security audit trail survives.
DELETE FROM dbo.AuditLogs
WHERE EntityName IN ('Campaign', 'CampaignRecipient', 'FormResponse', 'ResponseCorrection', 'ConsentRecord',
                     'Smslog', 'WhatsAppLog', 'Ivrslog', 'DialerCall', 'NumberFlag')
   OR (@AlsoClearDoNotContact = 1 AND EntityName = 'ContactSuppression');

-- After -----------------------------------------------------------------
SELECT 'AFTER' AS Stage,
       (SELECT COUNT(*) FROM dbo.Campaigns)            AS Campaigns,
       (SELECT COUNT(*) FROM dbo.CampaignRecipients)   AS Recipients,
       (SELECT COUNT(*) FROM dbo.FormResponses)        AS FormResponses,
       (SELECT COUNT(*) FROM dbo.FormResponseDetails)  AS ResponseDetails,
       (SELECT COUNT(*) FROM dbo.ResponseCorrections)  AS Corrections,
       (SELECT COUNT(*) FROM dbo.ConsentRecords)       AS ConsentRecords,
       (SELECT COUNT(*) FROM dbo.SMSLogs)              AS SmsLogs,
       (SELECT COUNT(*) FROM dbo.WhatsAppLogs)         AS WhatsAppLogs,
       (SELECT COUNT(*) FROM dbo.IVRSLogs)             AS IvrsLogs,
       (SELECT COUNT(*) FROM dbo.DialerCalls)          AS DialerCalls,
       (SELECT COUNT(*) FROM dbo.NumberFlags)          AS NumberFlags,
       (SELECT COUNT(*) FROM dbo.DialerUploads)      AS DialerUploads,
       (SELECT COUNT(*) FROM dbo.ContactSuppressions)  AS DoNotContact,
       (SELECT COUNT(*) FROM dbo.Forms)                AS Forms_Kept,
       (SELECT COUNT(*) FROM dbo.AuditLogs)            AS AuditLogs;

IF @Commit = 1
BEGIN
    COMMIT TRANSACTION;
    PRINT 'COMMITTED — campaign and dashboard data deleted.';
END
ELSE
BEGIN
    ROLLBACK TRANSACTION;
    PRINT 'PREVIEW ONLY — nothing was deleted. Set @Commit = 1 to apply.';
END
GO


/*  OPTIONAL — restart ids at 1 ------------------------------------------

    Only after the delete above has been committed. Not part of it, because
    it interacts with links already in the wild:

    A form link encrypts the campaign id it was minted for. Reseeding means a
    future campaign will be given id 1 again, and a link issued for the old
    campaign 1 would decode to that id. In practice such a link still fails —
    its CampaignRecipients row was deleted above, so resolution finds nothing
    — but the safer habit is to leave ids running forward and never let an old
    link name a new campaign at all.

    Skip this unless you specifically want ids to restart.

DBCC CHECKIDENT ('dbo.Campaigns',           RESEED, 0);
DBCC CHECKIDENT ('dbo.CampaignRecipients',  RESEED, 0);
DBCC CHECKIDENT ('dbo.FormResponses',       RESEED, 0);
DBCC CHECKIDENT ('dbo.FormResponseDetails', RESEED, 0);
DBCC CHECKIDENT ('dbo.SMSLogs',             RESEED, 0);
DBCC CHECKIDENT ('dbo.WhatsAppLogs',        RESEED, 0);
DBCC CHECKIDENT ('dbo.IVRSLogs',            RESEED, 0);
DBCC CHECKIDENT ('dbo.DialerCalls',         RESEED, 0);
DBCC CHECKIDENT ('dbo.NumberFlags',         RESEED, 0);
DBCC CHECKIDENT ('dbo.DialerUploads',     RESEED, 0);
*/
