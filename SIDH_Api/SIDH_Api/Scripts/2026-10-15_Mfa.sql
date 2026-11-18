/*
    2026-10-15  Two-step verification (TOTP) for operator accounts
    ------------------------------------------------------------------
    Adds the columns the API needs to hold an authenticator-app enrolment on a user.

      MfaEnabled        BIT NOT NULL DEFAULT 0   enrolment confirmed; sign-in then asks for a code
      MfaSecret         NVARCHAR(500) NULL       the TOTP secret, ENCRYPTED by the API (AES-256-GCM,
                                                 key = Mfa:EncryptionKey). Never plaintext. Holds a
                                                 pending secret while MfaEnabled = 0 (enrolment started,
                                                 not yet confirmed with a first code)
      MfaRecoveryCodes  NVARCHAR(MAX) NULL       JSON array of SHA-256 hashes of the single-use recovery
                                                 codes. The codes themselves are shown once and not kept
      MfaLastStep       BIGINT NULL              last accepted 30-second time step; a code is refused if
                                                 its step is not newer, so a code cannot be replayed
      MfaEnrolledAt     DATETIME2 NULL           when enrolment was confirmed

    Personal data: no new personal data. The secret is a credential, stored encrypted.

    >>> RUN THIS BEFORE DEPLOYING THE NEW API BUILD. <<<
    The build's Users entity includes these columns, so every query on Users fails with
    "Invalid column name 'MfaEnabled'" on a database that does not have them yet.
    The script is additive and harmless to the previous build (it ignores extra columns),
    so it is safe to run first.

    Idempotent: each column is added only if missing. Safe to run repeatedly.

    ------------------------------------------------------------------
    BREAK-GLASS: an operator has lost their device AND their recovery codes
    ------------------------------------------------------------------
    A database administrator can clear that one user's enrolment; the user then signs in
    with their password and, if their role requires it, enrols again from scratch:

        UPDATE dbo.Users
        SET    MfaEnabled = 0, MfaSecret = NULL, MfaRecoveryCodes = NULL,
               MfaLastStep = NULL, MfaEnrolledAt = NULL
        WHERE  UserName = N'<the user>';

    Record who ran it and why; the change is not audited by the application.
*/

SET NOCOUNT ON;

IF COL_LENGTH('dbo.Users', 'MfaEnabled') IS NULL
    ALTER TABLE dbo.Users ADD MfaEnabled BIT NOT NULL
        CONSTRAINT DF_Users_MfaEnabled DEFAULT (0);

IF COL_LENGTH('dbo.Users', 'MfaSecret') IS NULL
    ALTER TABLE dbo.Users ADD MfaSecret NVARCHAR(500) NULL;

IF COL_LENGTH('dbo.Users', 'MfaRecoveryCodes') IS NULL
    ALTER TABLE dbo.Users ADD MfaRecoveryCodes NVARCHAR(MAX) NULL;

IF COL_LENGTH('dbo.Users', 'MfaLastStep') IS NULL
    ALTER TABLE dbo.Users ADD MfaLastStep BIGINT NULL;

IF COL_LENGTH('dbo.Users', 'MfaEnrolledAt') IS NULL
    ALTER TABLE dbo.Users ADD MfaEnrolledAt DATETIME2 NULL;

SELECT c.name AS ColumnName, t.name AS DataType, c.max_length AS MaxLength, c.is_nullable AS IsNullable
FROM   sys.columns c
JOIN   sys.types   t ON t.user_type_id = c.user_type_id
WHERE  c.object_id = OBJECT_ID('dbo.Users') AND c.name LIKE 'Mfa%'
ORDER  BY c.column_id;
