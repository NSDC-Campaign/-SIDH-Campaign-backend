/*
    2026-10-16  Reduce stored IP addresses on form submissions to their network
    ------------------------------------------------------------------
    From this build the API stores, for each form submission, only the NETWORK of the candidate's
    IP address (203.0.113.57 -> 203.0.113.0; an IPv6 address keeps its first 48 bits) and a coarse
    "browser/OS/device" summary instead of the raw User-Agent. This script brings the rows that
    were written BEFORE that into line, so no full address is left at rest.

    No schema change. Personal data is only ever reduced, never added.

    Idempotent: an address already reduced is left as it is, so the script can be run again.
    Rows with no address, and loopback addresses (::1, 127.x), are left alone.

    The raw User-Agent text of existing rows is NOT touched here. If you decide it is not needed,
    uncomment the last statement (it blanks it; there is no way back).
*/

SET NOCOUNT ON;

DECLARE @before INT = (SELECT COUNT(*) FROM dbo.FormResponses
                       WHERE IpAddress IS NOT NULL AND IpAddress <> '');

-- IPv4, and IPv4-mapped IPv6 (::ffff:1.2.3.4): zero the last octet.
UPDATE dbo.FormResponses
SET    IpAddress = LEFT(IpAddress, LEN(IpAddress) - CHARINDEX('.', REVERSE(IpAddress))) + '.0'
WHERE  IpAddress LIKE '%.%.%.%'
  AND  IpAddress NOT LIKE '%.0'
  AND  IpAddress NOT LIKE '127.%';

-- IPv6 (no dots): keep the first three groups, zero the rest ("2001:db8:abcd:...:f012" -> "2001:db8:abcd::").
-- Needs at least three colons; shorter forms such as ::1 (loopback) are left alone.
UPDATE dbo.FormResponses
SET    IpAddress = REPLACE(
                       LEFT(IpAddress,
                            CHARINDEX(':', IpAddress, CHARINDEX(':', IpAddress, CHARINDEX(':', IpAddress) + 1) + 1) - 1)
                       + '::',
                       ':::', '::')   -- a compressed form ("2001:db8::1") would otherwise end in three colons
WHERE  IpAddress LIKE '%:%:%:%'
  AND  IpAddress NOT LIKE '%.%'
  AND  IpAddress <> '::1';

SELECT @before AS RowsWithAnAddress,
       (SELECT COUNT(*) FROM dbo.FormResponses
        WHERE IpAddress LIKE '%.%.%.%' AND IpAddress NOT LIKE '%.0' AND IpAddress NOT LIKE '127.%') AS Ipv4StillFull,
       (SELECT COUNT(*) FROM dbo.FormResponses
        WHERE IpAddress LIKE '%:%:%:%' AND IpAddress NOT LIKE '%.%' AND IpAddress NOT LIKE '%::') AS Ipv6StillFull;

/* Optional, irreversible. Uncomment only if the raw User-Agent of past submissions is not needed.
UPDATE dbo.FormResponses SET UserAgent = NULL WHERE UserAgent IS NOT NULL;
*/
