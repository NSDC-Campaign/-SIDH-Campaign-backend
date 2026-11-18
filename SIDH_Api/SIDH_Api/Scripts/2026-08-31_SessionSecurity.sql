/*
    2026-08-31  Session security (security assessment findings 5, 6 and 7)
    ------------------------------------------------------------------
    Supports server-side invalidation of access tokens and an idle timeout:

      LastActivityAt  when the session was last used by an authenticated request.
                      Drives the idle timeout: a session untouched for longer than
                      Jwt:IdleTimeoutMinutes is refused even though the JWT itself
                      has not yet expired (finding 7 — a session stayed alive for
                      more than an hour without activity).

      RevokedReason   why an inactive session ended — 'Logout', 'Refreshed',
                      'Superseded' (a newer login displaced it), 'IdleTimeout'.
                      Kept for the audit trail; the security decision is made on
                      IsActive alone.

    Findings 5 and 7 are both answered by the Refreshtokens row already carrying
    TokenId, the JTI of the access token issued with it. Authentication now checks
    that JTI on every request, so an access token stops working the moment its
    session row is deactivated — instead of remaining valid until it expires.

    Index on TokenId because that check runs per authenticated request; without it
    the lookup is a scan on every call.

    No PII is introduced.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.Refreshtoken', 'LastActivityAt') IS NULL
BEGIN
    ALTER TABLE dbo.Refreshtoken ADD LastActivityAt DATETIME2 NULL;
END
GO

IF COL_LENGTH('dbo.Refreshtoken', 'RevokedReason') IS NULL
BEGIN
    ALTER TABLE dbo.Refreshtoken ADD RevokedReason NVARCHAR(30) NULL;
END
GO

-- Existing sessions have no recorded activity. Seed from CreatedAt so they age out
-- naturally rather than being treated as idle-forever and logged out en masse.
UPDATE dbo.Refreshtoken
SET LastActivityAt = CreatedAt
WHERE LastActivityAt IS NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = 'IX_Refreshtokens_TokenId'
               AND object_id = OBJECT_ID('dbo.Refreshtoken'))
BEGIN
    CREATE INDEX IX_Refreshtokens_TokenId
        ON dbo.Refreshtoken (TokenId) INCLUDE (UserId, IsActive, LastActivityAt, ExpiresAt);
END
GO
