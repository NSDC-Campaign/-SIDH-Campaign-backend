/*
    2026-10-15  Store refresh tokens as hashes
    ------------------------------------------------------------------
    The API now stores a SHA-256 hash of each refresh token ("h1:" + lower-case hex,
    67 characters) instead of the token itself, so a read of the Refreshtoken table
    no longer yields credentials that can be replayed.

    NEW tokens are hashed by the application from the first request after deploy.
    This script converts the rows that were written BEFORE that, so no plaintext
    token remains at rest. It is optional for correctness (the API still accepts a
    legacy plaintext row until it is rotated or expires, at most Jwt:RefreshTokenDays)
    but it removes that window immediately.

    No schema change: Refreshtoken.RefreshToken is NVARCHAR(500), the hash is 67
    characters. The hash matches what the application computes: SHA-256 of the
    token's UTF-8 bytes. Tokens are Base64 (ASCII), so HASHBYTES over the VARCHAR
    value is byte-identical to the UTF-8 hash.

    Safe to run before OR after the new build is deployed:
      - before: the old build would no longer find the converted rows (the sessions
        of signed-in users end and they sign in again once);
      - after:  sessions continue, because the new build matches the hash.
    Run it right after deploying to avoid the interruption.

    Idempotent: only rows not already prefixed with 'h1:' are touched.
*/

SET NOCOUNT ON;

DECLARE @before INT = (SELECT COUNT(*) FROM dbo.Refreshtoken
                       WHERE RefreshToken IS NOT NULL AND RefreshToken NOT LIKE 'h1:%');

UPDATE dbo.Refreshtoken
SET    RefreshToken = 'h1:' + LOWER(CONVERT(VARCHAR(64),
                                    HASHBYTES('SHA2_256', CONVERT(VARCHAR(500), RefreshToken)), 2))
WHERE  RefreshToken IS NOT NULL
  AND  RefreshToken NOT LIKE 'h1:%';

SELECT @before AS RowsConverted,
       (SELECT COUNT(*) FROM dbo.Refreshtoken
        WHERE RefreshToken IS NOT NULL AND RefreshToken NOT LIKE 'h1:%') AS PlaintextRowsRemaining;
