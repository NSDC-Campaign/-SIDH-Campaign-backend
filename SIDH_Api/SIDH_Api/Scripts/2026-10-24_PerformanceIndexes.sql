/*
    2026-10-24  Indexes for the tables that grow with every campaign
    ------------------------------------------------------------------
    The message, call and audit tables had only a primary key, and several lookups by person or by provider message
    had no index at all, so each one read the whole table. That is invisible with a few thousand rows and slow with
    millions (a campaign to ~2 lakh candidates writes a row per person per channel).

    What each index is for:
      *_MessageId / _CallId      a provider's delivery report names the message or call it is about; without this, every
                                 report scans the table
      *_Campaign_Status          the campaign page and the dashboards count by campaign and status
      *_Reference                everything about one person: contact history, correction look-up, erasure.
                                 Includes the columns those read, so no second look-up is needed
      *_SentDate / _StartedOn    the retention purge and the "last N days" charts
      FormResponses (3)          by person, by campaign + outcome, and by date for the purge
      AuditLogs (2)              the newest entries (dashboard), one campaign's history, and the purge
      APITransactionLogs         the purge, by time

    These are ordinary (non-unique) indexes. They change no data, no column and no behaviour. Every insert into these
    tables now also writes to its indexes, which costs a little per row; that is the trade for reads that no longer
    scan. Nothing here needs the application to be stopped or changed.

    >>> RUN THIS BEFORE OR AFTER DEPLOYING; it is independent of any build. <<<
    Idempotent: an index that already exists is left alone, and a table or column that does not exist is skipped with
    a notice. On Azure SQL (and Enterprise/Developer editions) the indexes are built ONLINE, so reads and writes
    continue while they are created. On other editions the table is locked for writes while its indexes are built:
    with large tables, run it at a quiet time.
*/
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;

DECLARE @online NVARCHAR(30) =
    CASE WHEN CONVERT(INT, SERVERPROPERTY('EngineEdition')) IN (3, 5, 8) THEN N' WITH (ONLINE = ON)' ELSE N'' END;

DECLARE @wanted TABLE
(
    Id        INT IDENTITY(1,1) PRIMARY KEY,
    TableName SYSNAME       NOT NULL,
    IndexName SYSNAME       NOT NULL,
    KeyCols   NVARCHAR(200) NOT NULL,
    InclCols  NVARCHAR(200) NULL
);

INSERT INTO @wanted (TableName, IndexName, KeyCols, InclCols) VALUES
 (N'SMSLogs',            N'IX_SMSLogs_MessageId',               N'MessageId',                N'DeliveryStatus'),
 (N'SMSLogs',            N'IX_SMSLogs_Campaign_Status',         N'CampaignId, DeliveryStatus', N'SentDate'),
 (N'SMSLogs',            N'IX_SMSLogs_Reference',               N'ReferenceId',              N'CampaignId, SentDate, DeliveredDate, DeliveryStatus'),
 (N'SMSLogs',            N'IX_SMSLogs_SentDate',                N'SentDate',                 NULL),

 (N'WhatsAppLogs',       N'IX_WhatsAppLogs_MessageId',          N'MessageId',                N'DeliveryStatus'),
 (N'WhatsAppLogs',       N'IX_WhatsAppLogs_Campaign_Status',    N'CampaignId, DeliveryStatus', N'SentDate'),
 (N'WhatsAppLogs',       N'IX_WhatsAppLogs_Reference',          N'ReferenceId',              N'CampaignId, SentDate, DeliveredDate, ReadDate, DeliveryStatus'),
 (N'WhatsAppLogs',       N'IX_WhatsAppLogs_SentDate',           N'SentDate',                 NULL),

 (N'IVRSLogs',           N'IX_IVRSLogs_CallId',                 N'CallId',                   N'CallStatus'),
 (N'IVRSLogs',           N'IX_IVRSLogs_Campaign_Status',        N'CampaignId, CallStatus',   N'StartedOn'),
 (N'IVRSLogs',           N'IX_IVRSLogs_Reference',              N'ReferenceId',              N'CampaignId, StartedOn, EndedOn, CallStatus'),
 (N'IVRSLogs',           N'IX_IVRSLogs_StartedOn',              N'StartedOn',                NULL),

 (N'CampaignRecipients', N'IX_CampaignRecipients_Reference',    N'ReferenceId',              N'CampaignId, SentDate, FormSubmitted'),

 (N'FormResponses',      N'IX_FormResponses_Reference',         N'ReferenceId',              N'CampaignId'),
 (N'FormResponses',      N'IX_FormResponses_Campaign_Disposition', N'CampaignId, Disposition', N'SubmittedDate'),
 (N'FormResponses',      N'IX_FormResponses_SubmittedDate',     N'SubmittedDate',            NULL),

 (N'AuditLogs',          N'IX_AuditLogs_CreatedDate',           N'CreatedDate',              NULL),
 (N'AuditLogs',          N'IX_AuditLogs_Entity',                N'EntityName, EntityId, CreatedDate', NULL),

 (N'APITransactionLogs', N'IX_APITransactionLogs_RequestTime',  N'RequestTime',              NULL);

DECLARE @id INT = 1, @max INT = (SELECT MAX(Id) FROM @wanted);
DECLARE @t SYSNAME, @ix SYSNAME, @key NVARCHAR(200), @incl NVARCHAR(200), @sql NVARCHAR(MAX), @missing NVARCHAR(400);
DECLARE @created INT = 0, @existing INT = 0, @skipped INT = 0;

WHILE @id <= @max
BEGIN
    SELECT @t = TableName, @ix = IndexName, @key = KeyCols, @incl = InclCols FROM @wanted WHERE Id = @id;

    IF OBJECT_ID(N'dbo.' + QUOTENAME(@t), N'U') IS NULL
    BEGIN
        PRINT N'skipped  ' + @ix + N'  (table ' + @t + N' does not exist)';
        SET @skipped += 1;
    END
    ELSE IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = @ix AND object_id = OBJECT_ID(N'dbo.' + QUOTENAME(@t)))
    BEGIN
        PRINT N'exists   ' + @ix;
        SET @existing += 1;
    END
    ELSE
    BEGIN
        -- Every column the index names must exist; otherwise skip it with a notice rather than fail the whole script.
        SET @missing = NULL;
        SELECT @missing = ISNULL(@missing + N', ', N'') + LTRIM(RTRIM(s.value))
        FROM STRING_SPLIT(@key + ISNULL(N',' + @incl, N''), N',') s
        WHERE NOT EXISTS (SELECT 1 FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.' + QUOTENAME(@t)) AND c.name = LTRIM(RTRIM(s.value)));

        IF @missing IS NOT NULL
        BEGIN
            PRINT N'skipped  ' + @ix + N'  (missing column: ' + @missing + N')';
            SET @skipped += 1;
        END
        ELSE
        BEGIN
            SET @sql = N'CREATE NONCLUSTERED INDEX ' + QUOTENAME(@ix) + N' ON dbo.' + QUOTENAME(@t) + N' (' + @key + N')'
                     + ISNULL(N' INCLUDE (' + @incl + N')', N'') + @online + N';';
            EXEC sys.sp_executesql @sql;
            PRINT N'created  ' + @ix;
            SET @created += 1;
        END
    END

    SET @id += 1;
END

PRINT N'';
PRINT N'Indexes created: ' + CAST(@created AS NVARCHAR(10)) + N', already present: ' + CAST(@existing AS NVARCHAR(10)) + N', skipped: ' + CAST(@skipped AS NVARCHAR(10));
GO
