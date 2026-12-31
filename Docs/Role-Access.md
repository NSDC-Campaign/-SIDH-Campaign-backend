# Role-based access to the API

Added 16-Oct-2026. The code is in `Helpers/RoleAccess.cs`.

## What it does, and what it does not

Roles (Super Admin, Admin, Campaign Manager, Supervisor, Agent, Auditor, API User) have always existed in
the database and in the sign-in token, but nothing checked them: every signed-in user could call every
endpoint. This adds the check.

**It is switched on since 28-Dec-2026.** The lists for the roles on the Users page ship in `appsettings.json`
(`Authorization:Roles`); an App Service setting of the same name replaces a list. A policy with no list at all lets
any signed-in user through, except `DataProtection` and `UserManagement`, which then allow the Super Admin only.
Two safeguards:

- A user with the **Super Admin** role always passes every policy, so a mistyped list can never make an
  endpoint unreachable. (Rename it with the setting `Authorization__SuperRole` if your top role has another name.)
- The refusal is logged as a warning (`Access refused: user N holds none of the roles allowed for policy X`),
  with who and which policy, and nothing about the request.

## Who may do what (as shipped)

| Role | View | Download lists | Create, change, delete, send | Manage users | Privacy tools |
|---|---|---|---|---|---|
| Super Admin | Yes | Yes | Yes | Everyone | Yes |
| Admin | Yes | Yes | Yes | All but Super Admins and Admins | No |
| Campaign Manager | Yes | Yes | Yes | No | No |
| Supervisor | Yes | Yes | No | No | No |
| Auditor | Yes | No | No | No | No |
| Agent, API User, or no role | No | No | No | No | No |

Phone numbers are masked on screen for every role. Agent and API User are not offered on the Users page.

## The Users page (added 28-Dec-2026)

Account menu > Users, for Super Admin and Admin (`/api/users`). A new user gets an e-mail with a link, valid for 3 days
and usable once, and chooses their own password; it needs `Email__Password` and `App__PublicBaseUrl`. No table or column
was added: until a password is chosen, `Users.PasswordHash` holds a random placeholder starting with `invited:`.
Changing a role or deactivating an account ends that person's sessions at once. Accounts are never deleted. Nobody can
change their own role or deactivate themself, and the last active Super Admin cannot be demoted or deactivated. Every
action is in the audit log (`UserCreated`, `UserUpdated`, `UserInviteSent`, `UserDeactivated`, ...), without names or
e-mail addresses.

## The policies

| Policy | Guards | Used by |
|---|---|---|
| `CandidateDirectory` | The candidate list (names, masked phone, state), used by the candidate picker when pushing or sending a campaign | `GET /api/sidh/candidates` |
| `CampaignOperations` | Creating, changing, starting, stopping, scheduling, executing and pushing campaigns; audience and push previews | every non-read action on `/api/campaigns` |
| `Messaging` | Sending and retrying SMS, WhatsApp and IVRS | every non-read action on `/api/sms`, `/api/whatsapp`, `/api/ivrs` |
| `ContentManagement` | Uploading, changing and deleting forms and SMS templates | non-read actions on `/api/forms`, `/api/sms-templates` |
| `Reporting` | Dashboards, statistics, logs, reports, campaign lists and details, form responses, how often one person was contacted, and campaign analytics | every read on the controllers above, all of `/api/dashboard` and form responses, `/api/contact-history` and `/api/analytics` |
| `DataProtection` | The retention purge, erasure of one person's records, legal holds, the deletion log, a person's consent history, and looking up and correcting a person's submitted answers | all of `/api/retention`, `/api/consent` and `/api/corrections` (reads and changes) |
| `UserManagement` | The Users page | all of `/api/users` |
| `DataExport` | Downloading a list as an Excel file (on top of `Reporting`); each download is audited with its row count | `/api/forms/{id}/responses/export`, `/api/campaigns/{id}/skipped/export`, `/api/number-flags/export`, `/api/candidates/export` |

**`DataProtection` is different: it is closed by default.** Every other policy lets any signed-in user through until a role list is set. `DataProtection` deletes data, so with no list configured **only the Super Admin** may use it. To give it to a named role (for example a data-protection officer) set `Authorization__Roles__DataProtection`; the Super Admin always keeps access. The purge itself is separately switched off (`Retention__Enabled`) until the Client approves the periods (`Docs/Compliance/SIDH-PRIV-02`).

Not gated, on purpose: sign-in and password flows, the states list, the candidate form pages, and the provider webhooks (they have their own secrets).

**Dependency to remember:** a role that runs campaigns also needs `Reporting`, because opening the campaign
list and its details is a read.

## Setting a list

App Service settings (or `appsettings`), one per policy. Either form works:

```
Authorization__Roles__Reporting            = Admin,Campaign Manager,Supervisor,Auditor
Authorization__Roles__CampaignOperations   = Admin,Campaign Manager
```

Role names are not case sensitive. Changing a setting restarts the app, so it takes effect at once.

## Before you set anything: see who would be affected

```sql
SELECT u.UserName, u.IsActive, STRING_AGG(r.RoleName, ', ') AS Roles
FROM   Users u
LEFT JOIN UserRoles ur ON ur.UserId = u.UserId
LEFT JOIN Roles r      ON r.RoleId  = ur.RoleId
GROUP BY u.UserName, u.IsActive
ORDER BY u.UserName;
```

A user with no role at all is refused by every policy that has a list. Give them a role first.

## The original proposal (history)

Replaced by the table at the top. It was a guess at what each role is for; confirm it against how your team really works.

| Policy | Suggested roles |
|---|---|
| `CandidateDirectory` | Admin, Campaign Manager, Supervisor |
| `CampaignOperations` | Admin, Campaign Manager |
| `Messaging` | Admin, Campaign Manager |
| `ContentManagement` | Admin, Campaign Manager |
| `Reporting` | Admin, Campaign Manager, Supervisor, Auditor |

(Super Admin passes everything. Agent and API User get none of these, which means they can still sign in and
use anything left ungated, such as the states list and form listings.)

## Rolling it out safely

1. Run the query above and write down who holds which role.
2. Set **one** policy at a time, starting with `CandidateDirectory` (the most sensitive and least used).
3. After each, sign in as a user of a role you included and one you excluded, and open the screens that use
   it. A refused section shows the "no access" page (or its buttons are simply absent), and the log has a warning.
4. Keep a Super Admin account whose password you know, so that if something is wrong you can still get in.
5. To undo, delete the setting; that policy goes back to "any signed-in user".

## What the SPA does with it (added 16-Oct-2026)

The API refuses a call with `403` and `{"success":false,"message":"You do not have permission to do this."}`.
That message names no role or policy. So that users do not have to hit it to find out, the SPA asks
`GET api/auth/access` after sign-in and hides what the signed-in user would be refused:

| Policy | In the SPA |
|---|---|
| `Reporting` | Dashboard and Campaigns menu items and pages; the Responses tab on Forms; the "Do not contact" page (viewing); the "Contact history" page; the "Analytics" page |
| `CandidateDirectory` | The candidate picker in the push and send dialogs (the separate Candidates page was removed on 18-Nov-2026: it listed every candidate and nothing needed it) |
| `CampaignOperations` | New / edit / delete campaign; Send WhatsApp, Push to Ozonetel; adding and removing people on the do-not-contact list |
| `ContentManagement` | Upload, activate/deactivate and delete forms |
| `Messaging` | Nothing yet: the SMS and WhatsApp screens are switched off in the SPA |

Opening a section directly (typing the address) leads to a "You do not have access to this section" page.

Hiding is a courtesy, not the control: the API enforces the same rule on every call, and the answer
comes from the same code (`ConfiguredRolesHandler.IsPermitted`), so the two cannot disagree. If the
answer cannot be fetched the SPA shows everything and the API refuses what it must. The Users link
is the exception: it appears only once the API has said yes.

## Adding an endpoint later

A new controller must be listed in `RoleAccessConvention.Table` (with its policies) or `Exempt` (with a reason).
A test fails the build until it is, so a new area cannot appear without someone deciding who may use it.
