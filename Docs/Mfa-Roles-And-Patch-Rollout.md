# Switching on two-step verification and role lists, and confirming three patch items

Written 16-Oct-2026. Everything below is done by you on production; nothing here changes by itself.
Run `Scripts/Check_MfaAndRoleReadiness.sql` first: it is read-only and prints exactly who is affected.

## Part 1. Enforce two-step verification (MFA) for administrators

**What the setting does.** `Mfa__Enforce = true` makes two-step verification mandatory for the roles in
`Mfa__RequiredRoles` (default: Super Admin, Admin). It does not lock anyone out of an account:

| Administrator state | At next sign-in |
|---|---|
| Already enrolled | Password, then a 6-digit code (or a recovery code) |
| Not enrolled | Password, then they are walked through enrolment (QR code, first code, recovery codes) before a session is issued |
| Signed in before enforcement, holding a refresh token | Cannot renew the session (the API answers 401); the next sign-in goes through enrolment. This check was added on 16-Oct-2026 so that an old session cannot bypass the rule |

Only the access token that was already issued keeps working until it expires (15 minutes).

**Before you switch it on**
1. Run `Scripts/Check_MfaAndRoleReadiness.sql`. Section **1b** lists active administrators who have not enrolled.
2. Ask each of them to enrol **before** you enforce (SPA: the shield icon in the top bar, *Two-step verification*).
   They need a phone with an authenticator app (Microsoft Authenticator, Google Authenticator, etc.).
   Each must save the 10 recovery codes shown once.
3. Make sure `Mfa__EncryptionKey` is set on the App Service (it was added at the last release). Without it the API
   refuses to start when enforcement is on.
4. Make sure at least **two** people can sign in as administrators, so that one lost phone never leaves nobody.

**Switch on**
1. App Service > Environment variables: add `Mfa__Enforce` = `true`. Save (the app restarts).
2. Check: sign in as an enrolled administrator (code asked); sign in as a test administrator who is not enrolled
   (enrolment appears). The log shows `MfaSetupRequired` for the second.
3. Run section 1 of the readiness script again, a few days later: every active administrator should read ENROLLED.

**If an administrator loses their phone and recovery codes** a database administrator clears that one user's enrolment
(the statement is in the header of `Scripts/2026-10-15_Mfa.sql`, "BREAK-GLASS"). They then sign in with their password
and enrol again. Do not turn `Mfa__Enforce` off for everyone to solve one person's problem.

**To undo:** delete the `Mfa__Enforce` setting. Enrolled users keep being asked for a code; the rule for those
who never enrolled goes away.

## Part 2. Role lists (client approval first)

The API is ready (`Docs/Role-Access.md`); until a list is set for a policy, every signed-in user may use it.
Nothing changes until the client says who may do what.

**Step 1: get the facts.** Run the readiness script. Sections 2, 2b and 3 show the roles in use, anyone with no role,
and who would lose access under a mapping.

**Step 2: ask the client to approve or amend this table** (tick what each role may do). The pre-filled column is only a
proposal. Super Admin always has everything.

| Policy (what it covers) | Admin | Campaign Manager | Supervisor | Auditor | Agent | API User |
|---|---|---|---|---|---|---|
| **Candidate directory**: see the candidate list | proposed | proposed | proposed | - | - | - |
| **Campaign operations**: create, change, start, stop, send, push campaigns | proposed | proposed | - | - | - | - |
| **Messaging**: send SMS / WhatsApp / calls | proposed | proposed | - | - | - | - |
| **Content management**: upload, change, delete forms and templates | proposed | proposed | - | - | - | - |
| **Reporting**: dashboards, campaign lists, logs, form responses | proposed | proposed | proposed | proposed | - | - |

Approved by (name, role, date): ______________________________

**Step 3: apply one policy at a time**, in this order, checking after each (sign in as a user who should pass and one
who should not):

| Order | App Service setting | Example value |
|---|---|---|
| 1 | `Authorization__Roles__CandidateDirectory` | `Admin,Campaign Manager,Supervisor` |
| 2 | `Authorization__Roles__ContentManagement` | `Admin,Campaign Manager` |
| 3 | `Authorization__Roles__Messaging` | `Admin,Campaign Manager` |
| 4 | `Authorization__Roles__CampaignOperations` | `Admin,Campaign Manager` |
| 5 | `Authorization__Roles__Reporting` | `Admin,Campaign Manager,Supervisor,Auditor` |

Use the exact role names from the readiness script (spelling and spaces matter; case does not). Do **Reporting** last:
it also gates reading the campaign list and the dashboard, so a wrong list there is the most visible. A refused user sees
a "no access" page, and the log has `Access refused: user ... policy ...`.

**Before you set a list, check nobody who needs it has no role** (readiness script section 2b).

**To undo any one:** delete its setting.

## Part 3. Confirm the three patch items (P-01, P-09, P-11)

The workbook cannot say "fixed and live" for these until the evidence below exists. For each, I need the answer and,
where stated, a screenshot or an output line.

### P-01. Password reset (e-mail delivery)
The code is deployed (it was in the 15-Oct build). What is unconfirmed is e-mail **delivery**.
- Request a reset for a real administrator on the live site. Did the e-mail arrive? (Yes / No; screenshot of the
  received message with the sender and time, address blurred if you prefer.)
- If it did not: the live setting `Email__Password` (a Zoho *app password*, not the login password) is the usual
  cause; the log line is `PasswordResetEmailFailed`.
- Run on production: `SELECT TOP 20 Action, CreatedDate FROM AuditLogs WHERE Action LIKE 'PasswordReset%' ORDER BY AuditId DESC;`
  and look for anything you do not recognise since 11-Sep-2026.
- Run `Scripts/2026-09-18_AdminEmail.sql` if the admin account has no e-mail address on production.

### P-09. Session security (31-Aug build)
Needs two facts:
- The 11-Sep build is long superseded; the live build is now the 15/16-Oct one. Confirm the live API is the one you
  published on 16-Oct (App Service > Deployment Center, or the file dates in Kudu).
- `Scripts/2026-08-31_SessionSecurity.sql` has been applied to production. Check:
  `SELECT name FROM sys.columns WHERE object_id = OBJECT_ID('Refreshtoken') AND name IN ('LastActivityAt','RevokedReason');`
  (both names should come back).

### P-11. Developer workstation (Windows 10)
The workbook says Windows 10 ESU Year 1 ended **13-Oct-2026**. On this workstation (checked 16-Oct-2026):
- Build 19045.6456; the newest security update installed is **KB5126256 on 18-Sep-2026**. Nothing has been installed
  since the 13-Oct-2026 Patch Tuesday, and no ESU licence entry was visible. That is **not** proof of a problem (updates
  may simply be pending), but it means ESU Year 2 cannot be claimed.
- Ask IT: (a) is this machine enrolled in ESU Year 2 (ends 12-Oct-2027)? (b) if not, when is it moving to Windows 11?
  Then run *Settings > Update & Security > Check for updates*, and send the installed-updates list afterwards.
- Production is unaffected (PaaS); this is about the build machine only.

## What I will change in the workbook once you answer
- Part 1 done: the SEC-03 / authentication rows and P-13 get "MFA enforced on <date>" with the administrator count.
- Part 2 done: SEC-03 gets the approved matrix and the date each policy was enabled.
- Part 3: P-01, P-09, P-11 get real statuses and dates instead of the old 25-Sep / 25-Sep / 13-Oct targets.
Nothing is marked complete without your confirmation.
