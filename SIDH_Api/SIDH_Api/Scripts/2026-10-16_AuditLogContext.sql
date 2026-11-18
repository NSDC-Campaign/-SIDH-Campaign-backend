/*
    2026-10-16  Audit trail: record where an action came from
    ------------------------------------------------------------------
    AuditLogs recorded WHO (UserId), WHAT (Action, EntityName, EntityId) and WHEN. It could not
    answer "from where", which is the first question after a suspected misuse of an account.
    This adds three nullable columns:

      IpAddress  NVARCHAR(64) NULL    the client address. FULL for signed-in staff and for security
                                      events (failed sign-ins, lockouts, MFA, password changes), where
                                      the address is the evidence. TRUNCATED to its network for
                                      candidate-facing events, where the person is a Data Principal.
      UserAgent  NVARCHAR(100) NULL   a coarse "browser/OS/device" summary, never the raw header.
      Detail     NVARCHAR(500) NULL   short non-personal context for an event (for example how many
                                      recovery codes remain). Never candidate data.

    Existing rows keep NULL in all three: nothing is invented about the past.
    No personal data is added for candidates beyond a network-level address.

    >>> RUN THIS BEFORE DEPLOYING THE BUILD THAT CONTAINS IT. <<<
    The build's AuditLog entity includes these columns, so writing an audit row fails with
    "Invalid column name 'IpAddress'" on a database that does not have them. (Audit failures are
    swallowed by design, so the symptom would be silently missing audit rows, which is worse than an
    error. Run the script first.) It is additive and harmless to the previous build.

    Idempotent: each column is added only if missing.
*/

SET NOCOUNT ON;

IF COL_LENGTH('dbo.AuditLogs', 'IpAddress') IS NULL
    ALTER TABLE dbo.AuditLogs ADD IpAddress NVARCHAR(64) NULL;

IF COL_LENGTH('dbo.AuditLogs', 'UserAgent') IS NULL
    ALTER TABLE dbo.AuditLogs ADD UserAgent NVARCHAR(100) NULL;

IF COL_LENGTH('dbo.AuditLogs', 'Detail') IS NULL
    ALTER TABLE dbo.AuditLogs ADD Detail NVARCHAR(500) NULL;

SELECT c.name AS ColumnName, t.name AS DataType, c.max_length AS MaxLength, c.is_nullable AS IsNullable
FROM   sys.columns c
JOIN   sys.types   t ON t.user_type_id = c.user_type_id
WHERE  c.object_id = OBJECT_ID('dbo.AuditLogs') AND c.name IN ('IpAddress', 'UserAgent', 'Detail')
ORDER  BY c.column_id;
