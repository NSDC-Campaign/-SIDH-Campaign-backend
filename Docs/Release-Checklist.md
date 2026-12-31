# Next release: what to do, in this order

Covers everything built since the 15-Oct-2026 deployment (MFA and the first hardening round are already live).
Written 16-Oct-2026. Follow the steps in order; the order is what keeps the site up.

## What this release contains

| Change | Needs before deploy | Needs after deploy |
|---|---|---|
| Secrets removed from `appsettings.json` | App Service settings (step 2) | Delete the old config file (step 4) |
| Link codes and phone numbers no longer logged | none | Clean old logs (step 7) |
| Audit trail records IP address and device | **Database script (step 1)** | none |
| Candidate IP and user agent reduced to network and summary | none | Database script for old rows (step 5) |
| Provider API keys encrypted at rest | `Providers__EncryptionKey` (step 2) | Encrypt existing rows (step 6) |
| Role-based access (switched off until configured) | none | Optional, one policy at a time (step 9) |
| Tracking endpoint hardened, no-store on API responses | none | none |
| **Campaign analytics page** (ECharts; KPIs and charts by state, channel and campaign; one aggregated read `GET /api/analytics/dashboard`, counts only, Reporting role) | none | Publish the API and the web application. Do NOT run the analytics sample-data script on any shared database: it is for a local machine only |
| **India map on the analytics page** ("Map" tab: a pie per state of people targeted by channel, states shaded by response rate; state rows of `GET /api/analytics/dashboard` gain a per-channel split, counts only) | none | Publish the API and the web application. The map file `public/maps/india-states-lite.json` ships with the web application, so the Content-Security-Policy needs no change. Before publishing, take the 3 MB source file `public/maps/india-states.json` out of `public` so it is not deployed, and confirm the map's licence (simplemaps.com) allows this use |
| **New portal design** (top menu, light/dark switch, new dashboard; web application only, no API change) | none | Publish the web application. The font and the new `theme-init.js` are served by the app itself, so the Content-Security-Policy needs no change |
| **Smartflo dialer** (built and tested against a stand-in; Ozonetel stays the default) | none | Nothing, until the Smartflo account exists: then `Docs/Smartflo-Setup.md` (settings, webhook, first-test checklist) |
| **Dialer call log and wrong-number flags** (agents' calls get their own log instead of the IVRS log; a *Wrong Number* or *Invalid Num* disposition leaves the candidate out of every channel until cleared under the new *Numbers to fix* page; agent-call chart on the campaign page) | **Database script `Scripts/2026-11-11_DialerCallsAndNumberFlags.sql` (step 1)**. It also moves agent-assisted rows out of `IVRSLogs` (and updates the Power BI view `reporting.ContactEvents` where that schema still exists; it was removed from production on 2026-12-23) | Set the two Smartflo webhooks as in `Docs/Smartflo-Setup.md`. Add the new data sets (`DialerCalls`, `NumberFlags`) to the retention schedule SIDH-PRIV-02 |
| **Bulk SMS by Excel file through Tata Tele** (an SMS campaign has one Tata Tele template per language and each person gets one SMS in their language; a file has one language and up to 1.5 lakh people; test SMS before sending; a file with no clear answer waits for an operator and is never sent again by itself) | **Database script `Scripts/2026-12-23_BulkSmsFiles.sql` (step 1)**: the build does not work without it | Set `TataBulkSms__ClientId` and `TataBulkSms__Secret` (Key Vault), then `Sms__Provider` = `TataBulk`. An active SMS row on the providers screen overrides that setting. The campaign form shows the approved Tata Tele template of each language in a tab. The language comes from the end of the template name (`Training PMKVY-Odia`), because Tata labels every template `en`: the name of a new template must end the same way, or it cannot be used. Run the script again if it was run before 23 Dec 2026 evening: it now adds the table CampaignSmsTemplates. Set `App__ShortLinkBase` only once that link opens the form on a phone. Send a test SMS first |
| **Excel downloads** of form responses, skipped candidates, numbers to fix and the Candidates page (made by the API with the filters on screen, sent while being read and never kept on the server; reference IDs only, phone numbers and emails typed into answers hidden; replaces the CSV files) | none | Publish the API first, then the web application. Up to 10 lakh rows a file (`Export__MaxRows`); above 2 lakh rows one export runs at a time |
| **Performance indexes** on the message, call, audit and response tables (delivery reports, per-person look-ups, dashboards and the purge stop scanning whole tables) | **Database script `Scripts/2026-10-24_PerformanceIndexes.sql` (step 1)**; independent of any build, so it can be run before or after | none |
| **Contact history** (how many times one person was contacted, per channel and campaign; reference ID only; each look-up audited) | none (reads existing tables) | Uses the Reporting role list; new "Contact history" menu item once the web app is published |
| **Correction of a person's submitted answers** (privacy-administration endpoints; the old and new value, reason and the Client's request number are kept) | **Database script `Scripts/2026-10-23_ResponseCorrections.sql` (step 1)** | Needs the DataProtection role list, as for erasure |
| **Lawful basis, message class and purpose on every campaign** (marketing is only allowed with consent; existing campaigns show "basis not stated") | **Database script `Scripts/2026-10-22_CampaignLawfulBasis.sql` (step 1)** | The Client confirms the basis for each campaign, then (optionally) set `Campaigns__RequireLawfulBasis=true` |
| **Consent records** (the form asks for one clear agreement; each agreement or withdrawal is recorded with the notice version and cannot be edited) | **Database script `Scripts/2026-10-21_ConsentRecords.sql` (step 1)** | Deploy the API, then the web application, **then** set `Consent__Enforce=true` (see below) |
| **Retention purge, erasure by reference ID, legal hold** (all switched OFF; privacy-administration endpoints open to the Super Admin only) | **Database script `Scripts/2026-10-20_RetentionAndLegalHold.sql` (step 1)** | Nothing to do until the Client approves the periods (SIDH-PRIV-02); then set the `Retention__*` settings |
| **Do-not-contact list** (candidates can opt out from their form link; staff page; every send, retry and push skips them) | **Database script `Scripts/2026-10-19_ContactSuppressions.sql` (step 1)** | Check the new "Do not contact" page and the link at the foot of a form (step 8) |
| Host-header filtering (`AllowedHosts` = the live API host name only) | none | Check the site still answers on its address (step 8) |
| Reads of form responses and campaign recipients are audited | none | none |
| Account lockout, password rule, optional link expiry, candidate-directory audit | none | none |

## Steps

### 1. Database, before anything is deployed (mandatory)

Run on the **production** database, in this order. Each is additive and harmless to the build that is live now.

```
Scripts/2026-10-16_AuditLogContext.sql
Scripts/2026-10-19_ContactSuppressions.sql
Scripts/2026-10-20_RetentionAndLegalHold.sql
Scripts/2026-10-21_ConsentRecords.sql
Scripts/2026-10-22_CampaignLawfulBasis.sql
Scripts/2026-10-23_ResponseCorrections.sql
Scripts/2026-10-24_PerformanceIndexes.sql
Scripts/2026-11-11_DialerCallsAndNumberFlags.sql
Scripts/2026-12-23_BulkSmsFiles.sql
```

Why first: the new build checks the new `ContactSuppressions` table on every audience selection, send and retry, and writes three new columns on every audit row. Audit failures are swallowed by design,
so without the columns the symptom is audit rows that silently stop being written. Check the script's result
lists `IpAddress`, `UserAgent` and `Detail`.

`2026-10-24_PerformanceIndexes.sql` is not needed for any feature to work, only for speed, and it is independent of the build. On Azure SQL it builds the indexes online (reads and writes continue); on a table with millions of rows it can take minutes, so run it at a quiet time. It uses extra storage (roughly 1.5 times the size of the message tables it indexes).

(`Scripts/2026-10-15_Mfa.sql` should already have been run before the last release. If you are not sure, run it
again: it is idempotent.)

### 2. App Service settings

Add these **before** deploying, because the new build refuses to start without the first three. Use the values
the site runs on today, so nothing changes for users; rotate afterwards (section 3 of the secrets runbook).

| Setting | Notes |
|---|---|
| `Jwt__Key`, `App__LinkEncryptionKey` | Required. The values currently in use |
| Connection string `DefaultConnection` (type SQLAzure) | Required |
| `OzonetelWhatsApp__ApiKey`, `OzonetelWhatsApp__KookooId`, `Ozonetel__ApiKey`, `Ozonetel__UserName` | Needed for WhatsApp and campaign pushes |
| `Email__*` | For password-reset e-mails |
| `Mfa__EncryptionKey` | Already set last release |
| `Providers__EncryptionKey` | **New.** Base64 of 32 random bytes (command in the secrets runbook, section 4). Keep it |

Do not set Meta or Twilio values: they are not in use. Do not set `Security__RefuseExposedSecrets` yet.

> **Stop and check before every publish (learned 19-Oct-2026, when a publish with an empty settings list took the site down for days).**
> App Service > Environment variables must list at least `Jwt__Key` and `App__LinkEncryptionKey`, and the connection
> string must exist (as an App Service connection string or in `appsettings.production.json`). An empty list means the
> new build will not start and the site answers **503**. If it happens: add the settings, then Stop and Start the app.

> **Provider or region change gate.** If this release enables a provider or hosting region outside India (Twilio, Meta, a new messaging or
> analytics service, a new Azure region), do not publish until the Client's written approval and the entry in
> `Docs/Compliance/SIDH-PRIV-07` exist. Approval reference: ____________

> **Consent is switched off for now (24 Dec 2026).** The form does not show the agreement box, the privacy notice link or "Do not contact me again" (`SHOW_PRIVACY_LINES` in the web application's `form-render-page.ts`). **Keep `Consent__Enforce` false or unset while they are off**, otherwise every submission is refused.
>
> **Consent order.** `Consent__Enforce` ships OFF. Turn it on only after the web application that shows the agreement box is live; otherwise the old page, which cannot send the agreement, would have every submission refused. Order: database script, API, web application, then the setting. To undo, delete the setting.

> **Lawful basis.** After deploying, every existing campaign shows "Basis not stated" and keeps working. Once the Client has confirmed the basis for each (Edit campaign), set `Campaigns__RequireLawfulBasis=true` so that a campaign with no stated basis cannot be run, pushed or have links made. To undo, delete the setting.

### 3. Deploy the backend

Publish as usual. If anything is missing from step 2 the site will not start, and the log says exactly which
setting. Fix the setting; no redeploy is needed.

### 4. Remove the old config file from the server

Kudu (`https://<app>.scm.azurewebsites.net` > Debug console > `site/wwwroot`): delete
`appsettings.production.json`. Zip deploy does not remove it, and it still holds the old secrets.

### 5. Database: reduce stored IP addresses (any time after the deploy)

```
Scripts/2026-10-16_MinimiseStoredIpAddresses.sql
```

Brings old form submissions in line with the new rule: only the network of each address is kept. Safe to repeat.

**Unused table (also only after the deploy):**

```
Scripts/2026-12-24_DropFormFields.sql
```

Removes `dbo.FormFields`, which nothing uses any more. It stops without changing anything if the table holds rows. Do not run it
before the deploy: the older API counts its rows for the dashboard. Safe to repeat.

**Before deploying the build without the Excel candidate list:** finish "Sync all states" and set `Sidh__Source` to `Nsdc`. That
build does not start with `Sidh__Source` = `Database` or any other unknown value (it used to fall back to the mock list). Then,
after the deploy:

```
Scripts/2026-12-24_DropUnusedTables.sql
```

Deletes `dbo.CandidateImport` (the Excel list: names and phone numbers, not encrypted) and `dbo.DashboardWidgets`, with their
rows. It cannot be undone. It stops if the Excel list holds rows and no full NSDC sync has succeeded.

### 6. Encrypt the provider credentials already in the database

Set the App Service setting `Providers__EncryptExistingOnStartup` = `true`, restart the app, and look for this
line in the log stream:

```
Provider credentials encrypted at start-up: N value(s) in M row(s); ...
```

Then **remove the setting**. (It is safe to leave on, since it only acts on values still in clear, but a setting
that quietly changes data at start-up should not stay.) If you prefer a command: from `site/wwwroot` in Kudu,
`dotnet SIDH_Api.dll --encrypt-provider-secrets`. After this, a new provider row you enter in clear is picked up
and encrypted the same way, and until then it simply keeps working.

### 7. Clean the old logs

Secrets runbook, section 7: download what you want to keep, delete the originals from the server, and run
`backend/Tools/Scrub-LogFiles.ps1` on the copies.

### 8. Check it

- Sign in; an admin with MFA still gets the code prompt.
- Open a campaign and a form link; both work. The agreement box, the privacy notice link and the "Do not contact me again" link are switched off for now (see "Consent order" above), so the form shows none of them.
- Open **Do not contact** in the menu: the page loads and is empty (or shows entries). Do not test the opt-out on a real candidate's link.
- Open **Contact history** in the menu, enter a reference ID of someone who was contacted: counts appear per SMS, WhatsApp and calls, with the campaigns and the newest contacts. Look-ups appear in the audit trail as `ViewContactHistory`.
- A password-reset e-mail arrives.
- Log stream: no "Invalid column name", no "Refusing to start", and no warning about a credential in plain text.
- In the database, a recent audit row has an `IpAddress` and `UserAgent`; a new form response has an address
  ending `.0` (or `::`) and a user agent like `Chrome/Android/mobile`:

```sql
SELECT TOP 5 Action, IpAddress, UserAgent FROM AuditLogs ORDER BY AuditId DESC;
SELECT TOP 5 IpAddress, UserAgent FROM FormResponses ORDER BY ResponseId DESC;
```

### 9. Later, when you are ready

- Rotate every secret (secrets runbook, section 3), then set `Security__RefuseExposedSecrets` = `true`.
- Turn on role policies one at a time (`Docs/Role-Access.md`).
- Set `Forms__LinkValidityDays` once you have agreed a validity period with the client.
- Set `Mfa__Enforce` = `true` when every administrator has enrolled, and set the role lists once the client approves them: step by step, with a read-only check script and a client approval table, in `Docs/Mfa-Roles-And-Patch-Rollout.md`.

## If something goes wrong

| Symptom | Cause | Fix |
|---|---|---|
| Site will not start; log says a setting is missing | Step 2 incomplete | Add the setting named in the log |
| Audit rows stop appearing | Step 1 skipped | Run `2026-10-16_AuditLogContext.sql` |
| WhatsApp sends fail after step 6 | `Providers__EncryptionKey` changed or lost | Restore the original key. If it is gone, re-enter the provider credentials in clear and run step 6 again |
| Every request returns 400 "Invalid Hostname" | The API is reached by a name not in `AllowedHosts` (a custom domain, an API Management host) | Add that name to the App Service setting `AllowedHosts` (names separated by `;`), or set it to `*` to switch the check off while you find out which name |
| A role cannot open a screen (403) | A role policy list excludes it | Remove or correct the `Authorization__Roles__*` setting |
