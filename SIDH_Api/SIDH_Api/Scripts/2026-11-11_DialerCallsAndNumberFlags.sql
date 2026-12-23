/*
    2026-11-11  Dialer calls and wrong-number flags
    ------------------------------------------------------------------
    DPDP accuracy (Section 8(3)) and confidentiality: when an agent finds that a candidate's number is wrong (it
    reaches someone else) or does not exist, the Platform must stop sending that candidate's form link to it on
    every channel, because the link would otherwise reach a stranger.

    Adds two tables. Neither holds a name, a phone number or a call recording: only the SIDH reference ID.

    DialerCalls   one row per call an agent made from the outbound dialer (Smartflo) for an agent-assisted
                  campaign: how it ended and the disposition the agent chose. Until now these calls were written
                  into IVRSLogs, which is the log of AUTOMATED (IVRS) calls, so they were counted as IVRS calls.

    NumberFlags   candidates whose number is known to be wrong. While a flag is active (ClearedDate NULL) the
                  candidate is left out of every campaign on the channels it covers.
                    Reason    WrongNumber | InvalidNumber
                    Channel   All | SMS | WhatsApp | Voice          (the same values as ContactSuppressions)
                    Source    DialerDisposition                     (raised by the agent's disposition)
                    Detail    the evidence in a few words (the disposition), never contact details
                  A flag is cleared, not deleted: by staff with a note (ClearedBy set), or by a later call that the
                  agent marks as answered (ClearedBy NULL). One ACTIVE flag per person and channel.

    Also MOVES any agent-assisted (dialer) call rows already in IVRSLogs into DialerCalls, so the IVRS figures
    stop counting them. Only rows of campaigns whose channel is 'AgentAssisted' are moved; IVRS campaigns'
    rows are not touched. The move is one transaction: copied, then removed from IVRSLogs.

    >>> RUN THIS BEFORE DEPLOYING THE BUILD THAT CONTAINS IT. <<<
    The build checks NumberFlags on every audience selection and writes dialer call events to DialerCalls;
    without the tables both fail. The script is additive for the previous build, except that moved dialer
    rows no longer appear in the old build's IVRS figures (which is the point).

    Idempotent: safe to run repeatedly.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET QUOTED_IDENTIFIER ON;   -- required for the filtered indexes below

IF OBJECT_ID('dbo.DialerCalls', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.DialerCalls
    (
        DialerCallId       BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DialerCalls PRIMARY KEY,
        CampaignId         INT           NOT NULL CONSTRAINT FK_DialerCalls_Campaign REFERENCES dbo.Campaigns (CampaignId),
        ReferenceId        NVARCHAR(100) NOT NULL,
        CallId             NVARCHAR(200) NOT NULL,
        ProviderCampaignId NVARCHAR(100) NULL,
        CallStatus         NVARCHAR(50)  NULL,
        Answered           BIT           NOT NULL CONSTRAINT DF_DialerCalls_Answered DEFAULT (0),
        DurationSeconds    INT           NULL,
        HangupCause        NVARCHAR(100) NULL,
        Disposition        NVARCHAR(100) NULL,
        SubDisposition     NVARCHAR(100) NULL,
        Agent              NVARCHAR(50)  NULL,
        StartedOn          DATETIME2     NULL,
        EndedOn            DATETIME2     NULL,
        CreatedDate        DATETIME2     NOT NULL CONSTRAINT DF_DialerCalls_CreatedDate DEFAULT (SYSUTCDATETIME()),
        UpdatedDate        DATETIME2     NULL
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_DialerCalls_CallId' AND object_id = OBJECT_ID('dbo.DialerCalls'))
    CREATE UNIQUE INDEX UX_DialerCalls_CallId ON dbo.DialerCalls (CallId);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_DialerCalls_Campaign' AND object_id = OBJECT_ID('dbo.DialerCalls'))
    CREATE INDEX IX_DialerCalls_Campaign ON dbo.DialerCalls (CampaignId) INCLUDE (CallStatus, Answered, Disposition);

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_DialerCalls_Reference' AND object_id = OBJECT_ID('dbo.DialerCalls'))
    CREATE INDEX IX_DialerCalls_Reference ON dbo.DialerCalls (ReferenceId);

IF OBJECT_ID('dbo.NumberFlags', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.NumberFlags
    (
        NumberFlagId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_NumberFlags PRIMARY KEY,
        ReferenceId  NVARCHAR(100) NOT NULL,
        Reason       NVARCHAR(30)  NOT NULL,
        Channel      NVARCHAR(20)  NOT NULL,
        Source       NVARCHAR(30)  NOT NULL,
        Detail       NVARCHAR(100) NULL,
        CampaignId   INT           NULL,
        CallId       NVARCHAR(100) NULL,
        Agent        NVARCHAR(50)  NULL,
        FlaggedDate  DATETIME2     NOT NULL CONSTRAINT DF_NumberFlags_FlaggedDate DEFAULT (SYSUTCDATETIME()),
        ClearedBy    INT           NULL,
        ClearedDate  DATETIME2     NULL,
        ClearedNote  NVARCHAR(200) NULL
    );
END

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'UX_NumberFlags_Active' AND object_id = OBJECT_ID('dbo.NumberFlags'))
    CREATE UNIQUE INDEX UX_NumberFlags_Active
        ON dbo.NumberFlags (ReferenceId, Channel) WHERE ClearedDate IS NULL;

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_NumberFlags_ActiveByChannel' AND object_id = OBJECT_ID('dbo.NumberFlags'))
    CREATE INDEX IX_NumberFlags_ActiveByChannel
        ON dbo.NumberFlags (Channel) INCLUDE (ReferenceId, Reason, FlaggedDate) WHERE ClearedDate IS NULL;

-- Move dialer (agent-assisted) call rows out of the IVRS log. Rows whose call is already in DialerCalls are
-- only removed from IVRSLogs; rows without a call ID cannot be keyed and are moved with a generated one.
BEGIN TRANSACTION;

    INSERT INTO dbo.DialerCalls (CampaignId, ReferenceId, CallId, CallStatus, Answered, DurationSeconds, StartedOn, EndedOn, CreatedDate)
    SELECT l.CampaignId,
           l.ReferenceId,
           COALESCE(NULLIF(LTRIM(RTRIM(l.CallId)), N''), N'ivrslog-' + CAST(l.IVRSLogId AS NVARCHAR(20))),
           l.CallStatus,
           CASE WHEN l.CallStatus IN (N'Completed', N'Answered') THEN 1 ELSE 0 END,
           l.DurationSeconds,
           l.StartedOn,
           l.EndedOn,
           COALESCE(l.StartedOn, SYSUTCDATETIME())
    FROM   dbo.IVRSLogs  l
    JOIN   dbo.Campaigns c ON c.CampaignId = l.CampaignId
    WHERE  c.Channel = N'AgentAssisted'
      AND  NOT EXISTS (SELECT 1 FROM dbo.DialerCalls d
                       WHERE d.CallId = COALESCE(NULLIF(LTRIM(RTRIM(l.CallId)), N''), N'ivrslog-' + CAST(l.IVRSLogId AS NVARCHAR(20))))
      -- one row per call: when the same call was logged twice, keep the latest
      AND  l.IVRSLogId = (SELECT MAX(l2.IVRSLogId) FROM dbo.IVRSLogs l2
                          WHERE COALESCE(NULLIF(LTRIM(RTRIM(l2.CallId)), N''), N'ivrslog-' + CAST(l2.IVRSLogId AS NVARCHAR(20)))
                              = COALESCE(NULLIF(LTRIM(RTRIM(l.CallId)), N''), N'ivrslog-' + CAST(l.IVRSLogId AS NVARCHAR(20))));

    DECLARE @moved INT = @@ROWCOUNT;

    DELETE l
    FROM   dbo.IVRSLogs  l
    JOIN   dbo.Campaigns c ON c.CampaignId = l.CampaignId
    WHERE  c.Channel = N'AgentAssisted';

    DECLARE @removed INT = @@ROWCOUNT;

COMMIT TRANSACTION;

SELECT @moved AS DialerRowsCopied, @removed AS IvrsRowsRemoved;

-- The Power BI reporting view counted agents' calls through IVRSLogs; it now reads them from DialerCalls as well, so the
-- reporting figures are unchanged by the move. Only when the reporting schema exists (it was removed on 2026-12-23,
-- along with its scripts, as Power BI is not used; this step then does nothing).
IF SCHEMA_ID(N'reporting') IS NOT NULL
    EXEC (N'
CREATE OR ALTER VIEW reporting.ContactEvents AS
SELECT N''SMS'' AS Channel, l.CampaignId, l.ReferenceId,
       COALESCE(l.SentDate, l.DeliveredDate) AS EventDate,
       l.DeliveryStatus AS Status,
       CASE WHEN l.DeliveryStatus = N''Delivered'' THEN N''Reached''
            WHEN l.DeliveryStatus IN (N''Failed'', N''Error'', N''Undelivered'', N''Rejected'') THEN N''Failed''
            ELSE N''Other'' END AS Outcome
FROM dbo.SMSLogs l
WHERE COALESCE(l.SentDate, l.DeliveredDate) IS NOT NULL OR ISNULL(NULLIF(LTRIM(RTRIM(l.DeliveryStatus)), N''''), N''Pending'') <> N''Pending''
UNION ALL
SELECT N''WhatsApp'', l.CampaignId, l.ReferenceId,
       COALESCE(l.SentDate, l.DeliveredDate, l.ReadDate),
       l.DeliveryStatus,
       CASE WHEN l.DeliveryStatus IN (N''Delivered'', N''Read'') THEN N''Reached''
            WHEN l.DeliveryStatus IN (N''Failed'', N''Error'', N''Undelivered'', N''Rejected'') THEN N''Failed''
            ELSE N''Other'' END
FROM dbo.WhatsAppLogs l
WHERE COALESCE(l.SentDate, l.DeliveredDate, l.ReadDate) IS NOT NULL OR ISNULL(NULLIF(LTRIM(RTRIM(l.DeliveryStatus)), N''''), N''Pending'') <> N''Pending''
UNION ALL
SELECT N''Voice'', l.CampaignId, l.ReferenceId,
       COALESCE(l.StartedOn, l.EndedOn),
       l.CallStatus,
       CASE WHEN l.CallStatus IN (N''Completed'', N''Answered'') THEN N''Reached''
            WHEN l.CallStatus IN (N''Failed'', N''Error'', N''Busy'') THEN N''Failed''
            ELSE N''Other'' END
FROM dbo.IVRSLogs l
WHERE COALESCE(l.StartedOn, l.EndedOn) IS NOT NULL OR ISNULL(NULLIF(LTRIM(RTRIM(l.CallStatus)), N''''), N''Pending'') <> N''Pending''
UNION ALL
SELECT N''Voice'', d.CampaignId, d.ReferenceId,
       COALESCE(d.StartedOn, d.EndedOn, d.CreatedDate),
       d.CallStatus,
       CASE WHEN d.Answered = 1 OR d.CallStatus IN (N''Completed'', N''Answered'') THEN N''Reached''
            WHEN d.CallStatus IN (N''Failed'', N''Error'', N''Busy'') THEN N''Failed''
            ELSE N''Other'' END
FROM dbo.DialerCalls d;');

SELECT t.name AS TableName, c.name AS ColumnName, ty.name AS DataType, c.max_length AS MaxLength, c.is_nullable AS IsNullable
FROM   sys.columns c
JOIN   sys.tables  t  ON t.object_id = c.object_id
JOIN   sys.types   ty ON ty.user_type_id = c.user_type_id
WHERE  t.name IN (N'DialerCalls', N'NumberFlags')
ORDER  BY t.name, c.column_id;
