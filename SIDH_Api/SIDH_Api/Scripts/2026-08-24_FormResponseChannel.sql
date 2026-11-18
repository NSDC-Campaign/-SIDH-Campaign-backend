/*
    2026-08-24  Form-response channel detection
    ------------------------------------------------------------------
    Adds the delivery channel to FormResponses so a submission records
    HOW the candidate received the form link:

      Channel  'SMS' | 'WhatsApp'  (NULL = legacy rows, and links minted
               before the channel was carried in the encrypted link)

    The value is read from the link itself — Protect() now seals the
    campaign's channel into the AES-GCM payload alongside the campaign id
    and reference id — so it stays accurate even if the campaign's channel
    is edited after the links went out. Submissions arriving on a classic
    recipient token, or on a link minted before this change, fall back to
    the campaign's current channel at submit time.

    Existing rows are deliberately NOT backfilled: campaigns predating this
    change ran on the 'Form' channel (link-only, no outbound send), so there
    is no delivery channel to attribute to them.

    No PII is introduced.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.FormResponses', 'Channel') IS NULL
BEGIN
    ALTER TABLE dbo.FormResponses ADD Channel NVARCHAR(30) NULL;
END
GO
