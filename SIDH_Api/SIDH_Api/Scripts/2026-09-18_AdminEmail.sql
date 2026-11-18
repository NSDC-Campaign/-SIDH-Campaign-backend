/*
    2026-09-18  Admin e-mail for password reset
    ------------------------------------------------------------------
    Forgot-password now e-mails the reset link to Users.Email (Zoho SMTP). The
    admin account still carried the seed placeholder admin@example.com, so a reset
    link could never reach anyone. This sets the real mailbox of the account owner.

    No schema change: Users.Email (nvarchar(200), nullable) already exists.

    Personal data: one operator e-mail address, for the account owner's own login
    recovery (legitimate use).

    Idempotent: safe to run repeatedly; only touches the 'admin' account.
*/

UPDATE dbo.Users
SET    Email = N'kapil.sharma@wisethink.in'
WHERE  UserName = N'admin'
  AND  (Email IS NULL OR Email <> N'kapil.sharma@wisethink.in');

SELECT UserId, UserName, Email
FROM   dbo.Users
WHERE  UserName = N'admin';
