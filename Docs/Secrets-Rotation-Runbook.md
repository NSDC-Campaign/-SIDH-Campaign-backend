# Secrets: where they live now, and how to rotate them

Last updated 16-Oct-2026. Covers the SIDH API (`SIDH_Api`). Nothing in this document contains a secret.

## 1. What changed

`appsettings.json` no longer holds any credential, key or connection string. The API gets them from its
environment instead:

| Where | How secrets arrive |
|---|---|
| Azure (production) | App Service **application settings** (and the **connection string** setting). `:` is written `__`, e.g. `Jwt__Key`. |
| A developer machine | `dotnet user-secrets` (stored outside the project, in your user profile) plus `appsettings.Development.json`, which points at LocalDB and the message **simulators**. |

At start-up the API checks its own configuration and, in Production, **refuses to start** if the signing key,
the form-link key or the database connection is missing, or if the database is LocalDB. The error lists every
problem. It also logs a warning for each setting that still holds a value that was once committed or shipped
(see section 5).

> **Do not publish this build until section 3, step 2 is done.** If the App Service settings are not in place,
> the new deployment will refuse to start. The site that is running now is not affected until you redeploy.

## 2. The settings

"Required" means the API will not start (or the feature cannot work) without it.

| App Service setting | What it is | Needed? | Where to rotate it |
|---|---|---|---|
| `ConnectionStrings__DefaultConnection` (or a **Connection string** named `DefaultConnection`, type SQLAzure) | Azure SQL connection incl. password | **Required** | Azure portal: SQL server > Reset password (or create a dedicated least-privilege login) |
| `Jwt__Key` | Signs sign-in tokens. 32+ bytes | **Required** | Generate (section 4). Rotating signs everyone out |
| `App__LinkEncryptionKey` | Encrypts the per-candidate form links. Base64 of 32 bytes | **Required** | Generate (section 4). **Rotating invalidates form links already sent** (see below) |
| `Mfa__EncryptionKey` | Encrypts stored authenticator secrets. Base64 of 32 bytes | Required for MFA | **Do not rotate casually**: every enrolled user would have to enrol again |
| `Ozonetel__ApiKey`, `Ozonetel__UserName` | Ozonetel CloudAgent bulk upload | Required if you push campaigns to Ozonetel | Ozonetel portal (CloudAgent admin) |
| `OzonetelWhatsApp__ApiKey`, `OzonetelWhatsApp__KookooId` | Ozonetel WhatsApp send API (the active gateway) | **Required** for WhatsApp sends | Ozonetel portal |
| `Email__Host`, `Email__Port`, `Email__UserName`, `Email__Password`, `Email__SenderAddress` | Zoho Mail SMTP for password-reset e-mails | Required for reset e-mails | Zoho: Security > App Passwords (revoke the old one) |
| `Providers__EncryptionKey` | Encrypts the API keys stored in the `CommunicationProviders` table. Base64 of 32 bytes | Required if that table holds credentials | **Do not rotate casually**: values encrypted under an old key cannot be read under a new one. Then run the one-off encrypt step (`Docs/Release-Checklist.md`, step 6) |
| `Ozonetel__CallbackSecret` | Shared secret on the Ozonetel upload callback | Only if you enable the callback | Choose a long random string; put it in the callback URL |
| `MetaWhatsApp__AccessToken`, `__VerifyToken`, `__AppSecret` | Meta WhatsApp Cloud API | Only if Meta is enabled | Meta developer console |
| `Twilio__AccountSid`, `Twilio__AuthToken` | Twilio SMS | Only if Twilio is enabled | Twilio console |
| `Msg91__AuthKey`, `Msg91__WebhookSecret` | MSG91 | Only if MSG91 is enabled | MSG91 dashboard |
| `Sidh__ApiKey` | Key for the client's candidate API | If the client issues one | Client |

**Providers you do not use (Meta, Twilio, MSG91): do not set them. Revoke the old credentials at the provider
instead.** They were exposed, so leaving them valid, even unused, is a risk with no benefit.

### Rotating the form-link key

Links already sent to candidates are encrypted with the old key and will stop working after the change. Links
that use the older random recipient token keep working. Pick one:

- Rotate when no campaign is live and no outstanding links matter, **or**
- Rotate now and re-issue links for campaigns still collecting responses.

## 3. Order of operations

Nothing here needs downtime if done in this order.

1. **Prepare new values.** Generate the keys (section 4). At each provider, create the new credential and keep
   the old one working for now. Reset the SQL password last, at the moment you save it in step 2.
2. **Set the App Service settings** (portal: App Service > Settings > Environment variables, or Configuration).
   Add every *Required* row and the provider rows you use. Save: the app restarts and runs on the new values
   immediately, because settings override the config files. Check the log stream for the start-up warnings.
3. **Deploy the new build.** Then delete the old config files from the server: in Kudu
   (`https://<app>.scm.azurewebsites.net` > Debug console > `site/wwwroot`) remove `appsettings.production.json`.
   Zip deploy does not remove files that are no longer in the package, so the old file would otherwise stay.
4. **Stop Visual Studio from shipping the database password.** The publish profile keeps the connection string
   in `Properties/PublishProfiles/FolderProfile.pubxml.user` (the `DestinationConnectionStrings` block) and
   writes it into `appsettings.production.json` on every publish. In Visual Studio: Publish > Edit > Settings >
   Databases > untick *Use this connection string at runtime*, or delete that block from the file. Do this only
   **after** step 2, because the App Service setting must already hold the connection string.
5. **Revoke the old credentials** at each provider and in Zoho, and confirm the site still works.
6. **Switch on refusal.** Add the App Service setting `Security__RefuseExposedSecrets` = `true`. From then on
   the API will not start if any old value comes back.
7. **Clean up this machine** (section 6).

### After each step, check

- Log stream shows **no** "Configuration warning ... still a value that was committed" lines (only the
  `Email`/provider ones if you deliberately left them unset).
- You can sign in, and a password-reset e-mail arrives.
- A WhatsApp send through Ozonetel succeeds.
- A recently sent form link still opens (or, if you rotated the link key on purpose, a new one does).

## 4. Generating values (Windows PowerShell)

```powershell
function New-RandomBase64([int]$bytes) {
  $rng = New-Object System.Security.Cryptography.RNGCryptoServiceProvider
  $b = New-Object byte[] $bytes; $rng.GetBytes($b); $rng.Dispose()
  [Convert]::ToBase64String($b)
}
New-RandomBase64 48   # Jwt__Key
New-RandomBase64 32   # App__LinkEncryptionKey  (must decode to exactly 32 bytes)
New-RandomBase64 32   # Mfa__EncryptionKey      (set once, then leave alone)
```

Paste each into the portal directly. Do not save them in a file, an e-mail or a chat.

Azure CLI alternative, if you use it:

```bash
az webapp config appsettings set -g <resource-group> -n sidh --settings "Jwt__Key=<value>" "App__LinkEncryptionKey=<value>"
```

A later improvement is **Key Vault references** (`@Microsoft.KeyVault(SecretUri=...)` as the setting value), so
that no one ever types a secret into the portal. The application needs no change for it.

## 5. What the API checks at start-up

- Production refuses to start if: `Jwt:Key` is missing, a placeholder or under 32 bytes; the database connection
  is missing or LocalDB; `Mfa:Enforce` is on with no `Mfa:EncryptionKey`.
- Every environment logs a warning if the signing key, link key, database password or a provider credential is
  still one of the values that was committed or shipped. These are compared by hash, so the application does
  not contain the secrets. With `Security__RefuseExposedSecrets=true` the warning becomes a refusal in Production.
- It also warns when the e-mail password or the active WhatsApp provider's key is not set.

## 6. Local clean-up after rotation

These files on the development machine still contain the old values and can be deleted once everything is
rotated and the site is confirmed healthy:

- `backend/SIDH_Api/SIDH_Api/bin/Release/` and `obj/Release/` (old publish output and zip packages). Deleting
  them removes your last published package, so keep it until the new deployment is verified.
- Any copy of `appsettings.production.json`, and any old zip you uploaded to Azure.
- Any e-mails, chats or notes where a key was pasted. Treat those as exposed and rely on rotation, not deletion.

## 7. Logs that already contain link codes and phone numbers

Builds before 16-Oct-2026 wrote two kinds of secret into the application logs: candidate **form-link codes**
(the request log recorded the URL, and the code is in it) and recipients' **mobile numbers**. A link code lets
whoever holds it open that candidate's form, with their details pre-filled, and submit in their name. The
current build no longer logs either, but the **files already on the server are kept for over a year**, so they
need cleaning once the new build is live:

1. Deploy the new build first (so no new codes are written).
2. In Kudu (`https://<app>.scm.azurewebsites.net` > Debug console > `site/wwwroot/Logs`) download the
   `MyAppLog-*.txt` files you want to keep, then delete the originals from the server.
3. On your machine, clean the downloaded copies, first as a dry run:

```powershell
cd "D:\Projects\SIDH Communication Platform\backend\Tools"
.\Scrub-LogFiles.ps1 -Path "C:\path\to\downloaded\logs"
.\Scrub-LogFiles.ps1 -Path "C:\path\to\downloaded\logs" -Apply
```

The script keeps every other character, keeps the last four digits of a phone number, and prints counts only.
Run it again afterwards: it should report 0 for every row.

Also check the places that record URLs but are outside this application: **App Service logs > Web server
logging**, **Application Insights** (if attached) and any **Log Analytics** workspace. Each can hold the same
codes. Turn the first off if you do not need it, and treat the others the same way as the log files.

## 8. Developer machines

```powershell
cd backend\SIDH_Api\SIDH_Api
dotnet user-secrets set "Jwt:Key" "<any 32+ character value, for this machine only>"
dotnet user-secrets set "App:LinkEncryptionKey" "<Base64 of 32 bytes>"
dotnet user-secrets list      # shows names and values, so do not run it in front of others
```

Development reads `appsettings.Development.json` (LocalDB, simulators) and these user secrets. It never needs a
production credential, and should never be given one: a developer machine with the live connection string can
read or change live data and message real people.
