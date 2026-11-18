<#
.SYNOPSIS
    Makes the SQL that adds one portal user with one role. It does NOT connect to any database.

.DESCRIPTION
    The portal has no user-administration screen, so users are added in the database. This script asks for the
    password (hidden, twice), checks it against the portal's password rule, hashes it exactly as the API does
    (PBKDF2-SHA256, 100,000 iterations, 16-byte salt, 32-byte key: Helpers/PasswordHasher.cs) and writes a SQL file
    that inserts the user and their role. Run that file yourself on the database you mean (Azure portal Query
    editor, SSMS or sqlcmd), then delete it.

    The password is never written anywhere; only its hash is. The hash still lets someone try to guess the
    password offline, so treat the SQL file as confidential and delete it once run.

.EXAMPLE
    powershell -NoProfile -ExecutionPolicy Bypass -File .\Tools\New-PortalUser.ps1 -UserName client.tester -FullName "Client tester" -Role "Campaign Manager"
#>
param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[A-Za-z0-9._@-]{3,100}$')]
    [string]$UserName,

    [string]$FullName,

    [string]$Email,

    [ValidateSet('Super Admin', 'Admin', 'Campaign Manager', 'Supervisor', 'Agent', 'Auditor', 'API User')]
    [string]$Role = 'Campaign Manager',

    [string]$OutFile = (Join-Path (Get-Location) ("new-user-" + $UserName + ".sql"))
)

$ErrorActionPreference = 'Stop'

function Read-Plain([string]$prompt) {
    $secure = Read-Host -Prompt $prompt -AsSecureString
    $ptr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($ptr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($ptr) }
}

$password = Read-Plain "Password for $UserName"
$again = Read-Plain "Type it again"
if ($password -cne $again) { throw "The two passwords differ. Nothing was written." }

# The portal's rule for a new password (DTOs/Auth/StrongPasswordAttribute.cs): 8 to 128 characters, and at least
# three of upper-case, lower-case, digit, symbol. 12 or more characters is recommended for an account given out.
if ($password.Length -lt 8 -or $password.Length -gt 128) { throw "The password must be 8 to 128 characters. Nothing was written." }
$classes = @('[A-Z]', '[a-z]', '[0-9]', '[^A-Za-z0-9]') | Where-Object { $password -cmatch $_ }
if (@($classes).Count -lt 3) { throw "The password needs at least three of: upper-case, lower-case, number, symbol. Nothing was written." }
if ($password.Length -lt 12) { Write-Warning "A password of 12 or more characters is recommended for an account you give to someone else." }

# The same hash as Helpers/PasswordHasher.cs: "{iterations}.{saltBase64}.{hashBase64}".
$iterations = 100000
$salt = New-Object byte[] 16
$rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
try { $rng.GetBytes($salt) } finally { $rng.Dispose() }
$kdf = New-Object System.Security.Cryptography.Rfc2898DeriveBytes($password, $salt, $iterations, [System.Security.Cryptography.HashAlgorithmName]::SHA256)
try { $key = $kdf.GetBytes(32) } finally { $kdf.Dispose() }
$hash = "$iterations." + [Convert]::ToBase64String($salt) + "." + [Convert]::ToBase64String($key)
$password = $null; $again = $null

function Sql([string]$value) { if ([string]::IsNullOrWhiteSpace($value)) { 'NULL' } else { "N'" + $value.Replace("'", "''") + "'" } }

$sql = @"
/*
    Adds portal user $UserName with the role "$Role".
    Made by Tools/New-PortalUser.ps1 on $(Get-Date -Format 'yyyy-MM-dd HH:mm').
    CONFIDENTIAL: contains a password hash. Delete this file once it has been run.
    Safe to run twice: it refuses if the user name is already taken.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

IF EXISTS (SELECT 1 FROM dbo.Users WHERE UserName = $(Sql $UserName))
BEGIN
    RAISERROR (N'A user with that name already exists; nothing was changed.', 16, 1);
    RETURN;
END

IF NOT EXISTS (SELECT 1 FROM dbo.Roles WHERE RoleName = $(Sql $Role))
BEGIN
    RAISERROR (N'The role does not exist in this database; nothing was changed.', 16, 1);
    RETURN;
END

BEGIN TRANSACTION;

DECLARE @UserId INT;
INSERT INTO dbo.Users (UserName, PasswordHash, FullName, Email, IsActive)
VALUES ($(Sql $UserName), N'$hash', $(Sql $FullName), $(Sql $Email), 1);
SET @UserId = SCOPE_IDENTITY();

INSERT INTO dbo.UserRoles (UserId, RoleId)
SELECT @UserId, RoleId FROM dbo.Roles WHERE RoleName = $(Sql $Role);

COMMIT TRANSACTION;

-- Check: one row, active, with the role.
SELECT u.UserId, u.UserName, u.FullName, u.IsActive, r.RoleName
FROM dbo.Users u
JOIN dbo.UserRoles ur ON ur.UserId = u.UserId
JOIN dbo.Roles r      ON r.RoleId  = ur.RoleId
WHERE u.UserName = $(Sql $UserName);
"@

[System.IO.File]::WriteAllText($OutFile, $sql, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "Written: $OutFile"
Write-Host "Run it on the database you mean, then delete the file (it holds the password hash)."
