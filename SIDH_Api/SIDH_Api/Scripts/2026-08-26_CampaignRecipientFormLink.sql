/*
    2026-08-26  Per-recipient form link
    ------------------------------------------------------------------
    Records the encoded form-link value handed to Ozonetel for a candidate:

      FormLinkCode  the AES-GCM payload from FormLinkProtector.Protect(), exactly
                    as pushed. The public URL is composed at read time as
                    {App:PublicBaseUrl}/form/{FormLinkCode}.

    Why it has to be STORED rather than recomputed: Protect() draws a fresh random
    nonce on every call, so minting the value again for the same campaign and
    reference produces a DIFFERENT string. Both decrypt to the same payload and
    both work, but only the stored one is the link the candidate was actually
    given — and only the stored one stays stable across page loads.

    Only the code is kept, not a full URL. Ozonetel prepends the domain on their
    side, so the code is the entire value that leaves this system; storing a URL
    would mean recording a domain we never sent.

    Existing rows are NOT backfilled and cannot be: the nonce that produced their
    link is gone. They report no link rather than a freshly minted one, because
    labelling a new link as "what was sent" would be false.

    No PII is introduced — the payload holds only the campaign id, the SIDH
    reference and the delivery channel. It is, however, a bearer value: anyone
    holding it can submit that candidate's form, so it belongs in admin views
    only and not in candidate-facing output or casual exports.

    Idempotent: safe to run repeatedly.
*/

IF COL_LENGTH('dbo.CampaignRecipients', 'FormLinkCode') IS NULL
BEGIN
    ALTER TABLE dbo.CampaignRecipients ADD FormLinkCode NVARCHAR(400) NULL;
END
GO
