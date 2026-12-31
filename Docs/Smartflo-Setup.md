# Smartflo (Tata Tele Business) dialer: setup and first-account checklist

Status (11-Nov-2026): **pushes work on the real account; the webhook and the wrong-number flags are tested locally with simulated Smartflo events, not yet with real calls.** Smartflo's published reference leaves many response bodies undocumented, so the first real test is expected to need small adjustments, most of them settings (below), not code.

Smartflo is the default dialer (`Dialer__Provider=Smartflo`); Ozonetel is used only when that setting says so.

## What it does

1. **Push.** On a campaign whose channel is *Agent assisted*, **Push** now sends the candidates to Smartflo instead of Ozonetel (when `Dialer__Provider=Smartflo`). For each SIDH campaign the app keeps one Smartflo **lead list** named `SIDHC<campaign number>` (found by name, created if missing; Smartflo refuses special characters in list names) and adds the candidates to it in batches. Each lead carries: phone number (`field_0`), reference ID (`field_5`), candidate form link code (`field_6`), agent form link code (`field_7`); only the codes, not whole links (`Smartflo__SendFullFormLinks=false`, the default) and the SIDH campaign number (`field_8`, so call events name the SIDH campaign exactly). **No name, e-mail or address is sent.** A list created before `field_8` existed keeps three custom fields: delete it in the portal and push again. Opted-out people are left out, as before.
2. **Dialer campaign.** The Smartflo **dialer campaign is created once in the Smartflo portal** (agents, caller ID, disposition list, active hours, retry rules, screen pop-up). On the SIDH campaign, *Edit campaign* and type the **Smartflo dialer campaign ID** in the field that was the Ozonetel campaign name. The app attaches the list to that dialer campaign (`Smartflo__AutoAttachList=true`, the default: it reads the campaign, sends its existing lists back with ours added, and reads it again to confirm nothing else changed); when that is off or fails, the push result tells the operator: *attach the list `SIDH-C…` to dialer campaign … in the portal, then start the campaign.* Starting and stopping a dialer campaign is portal-only (Smartflo publishes no API for it).
3. **Call results.** Smartflo posts a webhook when a call ends and when an agent sets a disposition. The app records each call in the **dialer call log** (`DialerCalls`: status, answered, duration, hang-up reason, disposition, agent ID, start/end; no number and no recording), kept apart from the IVRS log of automated calls. Calls appear under **Contact history** and in the campaign page's *Agent calls by disposition* chart. A late "missed" event can never overwrite an answered call.
4. **Wrong numbers.** A disposition of *Wrong Number* or *Invalid Num* flags the candidate (`NumberFlags`, reference ID only). While flagged they are left out of every campaign on every channel (push, WhatsApp, SMS, IVRS, form links); the review step shows them unticked in a *wrong number* group. **Privacy > Numbers to fix** lists the flags by state, exports them as an Excel file for SIDH, and clears a flag with a note once SIDH has the right number. A later call marked *Answered*, *INTRESTED* or *Call Back Later* clears the flag itself. *Not Reachable* is recorded but flags nothing.

## Settings (App Service)

| Setting | Meaning |
|---|---|
| `Dialer__Provider` | `Ozonetel` (default) or `Smartflo` |
| `Smartflo__ApiToken` | A **portal API token** (Smartflo portal > API Connect > API Tokens). Preferred: it can be limited by scope and source address and is not the account password. Portal tokens expire after at most 90 days: put the expiry date in the secrets runbook |
| `Smartflo__Email`, `Smartflo__Password` | Fallback if no API token: the app signs in and renews the one-hour token itself |
| `Smartflo__SendFullFormLinks` (false) | False: `field_6`/`field_7` carry only the link codes and the pop-up URL adds the site address. True: whole links built from `App__PublicBaseUrl`. After changing it, delete the SIDHC lists in the portal and push again (leads already in a list keep their old values) |
| `Smartflo__CandidateUrlField` (field_6) | Empty stops sending the candidate's code (nothing in Smartflo uses it yet); the list keeps the column |
| `Smartflo__WebhookSecret` | Required for the webhook (it refuses every call without one). Put the same value in the webhook header (below) |
| `Smartflo__BatchSize` (200), `Smartflo__RequestsPerSecond` (2) | Smartflo publishes no batch limit; its rate limit is account-wide (the trunk's calls per second, HTTP 429 when exceeded; the app waits and retries) |
| `Smartflo__AutoAttachList` (true) | Attach the list to the dialer campaign by API (`PUT dialer/campaign/{id}` with `lead_list_map`, the campaign's existing lists included). Set false to attach by hand |
| `Smartflo__DuplicateOption` (skip) | `skip`, `overwrite` or `clone` for a number already in the list |
| `Smartflo__ListNamePrefix` (SIDHC) | Prefix of the lead list name (letters and digits only) |
| `Smartflo__PhoneField`, `ReferenceField`, `CandidateUrlField`, `AgentUrlField`, `CampaignField` | Lead column names (`field_0`, `field_5`, `field_6`, `field_7`, `field_8`) if Smartflo's real names differ. `CampaignField` empty stops sending the SIDH campaign number |
| `Smartflo__ListFields__0..3` | Names given to the custom fields when a list is created (`ReferenceId`, `CandidateForm`, `AgentForm`, `SidhCampaign`) |
| `Smartflo__WrongNumberDispositions`, `InvalidNumberDispositions`, `NumberWorksDispositions` | The portal's dispositions, by name or code, that flag a number (`Wrong Number`/`WNu`; `Invalid Num`/`INNUM`) or clear a flag (`Answered`/`ANS`, `INTRESTED`/`FqEEF`, `Call Back Later`/`CBLN`). Matching ignores case. Values set here are added to these |
| `Smartflo__BulkLeadsPath`, `ListPath`, `ListsPath`, `DialerCampaignPath`, `LoginPath` | API paths, if they differ |

Never put credentials in `appsettings.json` (a test fails if they are there).

## Webhook (configure in the Smartflo portal: API Connect > Webhook > Add Webhook)

- **URL:** `https://<api host>/api/webhooks/smartflo/call-events`, method POST.
- **Content type:** JSON (form-encoded also works).
- **Two webhooks**, same URL and header, both with **Call type: Dialer**, direction **Outbound** (not *Click to call*, which is for click-to-call API calls the app does not make):
  1. Trigger **Call hangup (Missed or Answered)**.
  2. Trigger **Disposition Status Updated (Dialer)**.
- Webhooks must first be enabled on the account by Tata Cloud Telephony support. **Time zone: UTC** (the app reads the times as UTC).
- **Headers:** add `X-Webhook-Token` = the value of `Smartflo__WebhookSecret`. Smartflo cannot reach `localhost`: point the webhooks at the deployed API.
- **Body:** only what the app uses, so no phone number and no recording reach it.

  Hangup:
  ```json
  { "call_id": "$call_id", "uuid": "$uuid", "campaign_id": "$campaign_id", "campaign_name": "$campaign_name",
    "broadcast_lead_fields": "$broadcast_lead_fields", "call_status": "$call_status", "call_connected": "$call_connected",
    "start_stamp": "$start_stamp", "answer_stamp": "$answer_stamp", "end_stamp": "$end_stamp", "billsec": "$billsec",
    "hangup_cause_code": "$hangupcause_code", "hangup_cause_key": "$hangupcause_key", "agent": "$answered_agent" }
  ```
  Disposition:
  ```json
  { "call_id": "$call_id", "campaign_id": "$campaign_id", "campaign_name": "$campaign_name", "lead_fields": "$lead_fields",
    "disposition": "$disposition", "sub_disposition": "$sub_disposition", "call_status": "$call_status", "agent": "$agent" }
  ```
- Smartflo retries twice only, and the event must name the person: the lead's reference ID (`field_5`) has to appear in the lead fields. An event without it is ignored and logged. A variable Smartflo leaves unfilled (such as `$agent`) is treated as empty.

## First real test: what to check, in order

1. Sign-in works (or the API token is accepted); a push returns 200.
2. The list `SIDH-C<n>` appears in Smartflo with the leads, and the reference ID and links are in the right columns. If the list was created but the app says its id could not be found, send the lead-list response to us: the id field name differs.
3. The bulk upload accepted the batch size; if not, lower `Smartflo__BatchSize`.
4. Attach the list to the dialer campaign in the portal (or test `AutoAttachList` on a spare campaign and check the campaign's other lists were not replaced).
5. **Screen pop-up:** set the dialer campaign's *Screen Pop-Up URL* to `https://<web app host>/form/` followed by Smartflo's placeholder for the **AgentForm** field (`field_7`), and confirm the agent's screen opens the right candidate's form. The lead holds only the code, so without this the agent cannot open the form. This is the most important check.
6. Make a test call, set a disposition, and confirm the webhook arrives: a row in `DialerCalls` for the right SIDH campaign, the call under **Contact history** and in the campaign's *Agent calls* chart, and the status correct (answered, no answer, busy). Then set *Wrong Number* on a test call and check the candidate appears under **Numbers to fix** and in the push review's *wrong number* group.
7. Check the log stream shows no *Smartflo webhook call rejected* lines other than for outside callers.

## Questions to send to Smartflo (open points in their documentation)

See the list agreed on 27-Oct-2026: screen pop-up placeholders, lead field names and the 11-or-29 custom-field limit, bulk-upload size and batch status, API control of campaigns, webhook signing and sending addresses, disposition lists, API-token address restriction against our Azure outbound address, DND and erasure behaviour, data location and retention, and a data processing agreement.

## Not built yet (waiting on Smartflo's answers)

- **Keypad survey by IVR.** Smartflo's IVR sends a call to a destination; it does not collect and return answers. Its *API Dialplan* lets our server decide where a call goes next and sees the last key pressed, which may allow a question-by-question flow (one IVR per question, our server storing each answer and routing to the next). Smartflo's documentation does not show that this works for outbound calls, so it needs Smartflo's confirmation first.
- Pushing our do-not-contact list to Smartflo's DND list, and bulk delete of leads on erasure.
- A rule for *Not Reachable* (for example flag after N unanswered calls): recorded today, the threshold is still to be agreed.
- Removing the Ozonetel code once Smartflo is verified (also rotate and delete the Ozonetel keys).
