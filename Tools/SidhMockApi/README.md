# Mock SIDH candidate API

A stand-in for the SIDH candidate API, **for development and performance tests only**. It makes synthetic candidates
in the same format as the old Azure API Management mock and pages them with `offset` and `limit`, like the real SIDH
API will. It is a separate program: it is not part of the platform API and is never deployed with it.

## The data

- Generated on demand, nothing stored. Candidate number *i* is the same on every run (fixed `Seed`), so results can
  be compared between test runs.
- Reference IDs `SIDHM0000001`, `SIDHM0000002`, … (the `M` marks mock data).
- **Phone numbers start with 5.** Indian mobile numbers start with 6–9, so these are nobody's number. Even so,
  **never point a real dialer, SMS or WhatsApp gateway at this data**: keep the platform's providers on their
  simulators while testing.
- State IDs, names and language codes match the platform's `States` table, so campaigns that target a state find
  candidates. About 3% of records have the optional fields empty, as in the original mock.
- **How many per state** is the `States` setting. As shipped: **Haryana (8) 1.2 lakh, Punjab (20) 1.4 lakh**, no
  other state, 2.6 lakh in all. They are laid out state by state in state-ID order, so `SIDHM0000001`–`SIDHM0120000`
  are Haryana and `SIDHM0120001`–`SIDHM0260000` are Punjab, on every run. Empty `States` to use `Count` instead, spread
  over all states by population.
- **Changing one candidate** (for example a phone number): copy `overrides.example.json` to `overrides.json` and edit
  it. Each entry names a `referenceId` and the fields to change; `null` empties a field. The mock re-reads the file
  whenever it is saved, no restart; the platform sees it within its cache time (`Sidh__CacheSeconds`, 30 s). A
  half-saved file keeps the previous changes. `stateId`/`state` cannot be changed there. `overrides.json` is ignored
  by Git, so your own test phone numbers go there and nowhere else.
- Optional `SeedFile`: a JSON list in the same format served first (for example your own team's test records). Keep
  that file out of the repository.
- **The data as a file**, if you need one: open the list without `offset`/`limit`, e.g.
  `http://localhost:5299/api/sidhcandidates?stateId=8`, and save the page (about 26 MB for 1.2 lakh).

## Run it on your machine

From Visual Studio (F5): it opens on `http://localhost:5299` with the settings in `appsettings.json`. Or from a terminal:

```
dotnet run --project Tools/SidhMockApi
```

Then, for the platform API (App Service settings, or command-line arguments locally):

```
Sidh__BaseUrl   = http://localhost:5299
Sidh__UsersPath = /api/sidhcandidates
```

Check it: `http://localhost:5299/` shows the settings and how many candidates each state has;
`http://localhost:5299/api/sidhcandidates?offset=0&limit=5` shows five candidates.

## The request

```
GET /api/sidhcandidates?offset=0&limit=500                 every state
GET /api/sidhcandidates?stateId=8&offset=0&limit=500       one state (Haryana)
GET /api/sidhcandidates?stateId=8,14&offset=0&limit=500    several (also: stateId=8&stateId=14)
```

The response: `{ "total": N, "count": n, "offset", "limit", "data": [...] }`. With a state filter, `total` is the
number of candidates in those states and the paging runs through them only. An unknown state gives `total` 0; a
`stateId` that is not a whole number gives 400. A `limit` above `MaxLimit` is cut down to it.

The platform reads 500 per request (`Sidh__PageSize`) and keeps going until it has `total` candidates (four requests
at a time; `Sidh__MaxParallelRequests` = 1 makes it strictly one after another). It does not send `stateId` yet.

## Settings (`MockSidh:` in appsettings.json, or `MockSidh__…` as App Service settings)

| Setting | Default | Meaning |
|---|---|---|
| `States` | { "8": 120000, "20": 140000 } | Exactly how many candidates per state ID. When set, `Count` is ignored |
| `Count` | 11 | With `States` empty: how many candidates, spread over all states |
| `OverridesFile` | overrides.json | Changes to single candidates (see above). Missing file = no changes |
| `Seed` | 20261118 | Same seed = same candidates |
| `Path` | /api/sidhcandidates | The endpoint |
| `Envelope` | true | true: `{ "total": N, "count": n, "offset", "limit", "data": [...] }` (`total` = all candidates, `count` = how many in this page). false: a plain list, like the old mock |
| `MaxLimit` | 5000 | Largest page; a bigger `limit` is cut down to this |
| `AllWithoutPaging` | true | With no `offset`/`limit`: send everything (old mock behaviour) |
| `DelayMs` | 0 | Extra delay per request, to imitate a slow network or a busy SIDH server |
| `ApiKey`, `ApiKeyHeader` | empty, X-Api-Key | If set, requests must carry the key in that header |
| `SeedFile` | empty | JSON list served before the generated candidates |

## Deploy it to Azure (for a test on the hosted platform)

Create a small **separate** App Service (Linux, .NET 10), not the platform's. Publish this folder to it:

```
dotnet publish Tools/SidhMockApi -c Release -o publish/sidh-mock
```

and deploy the `publish/sidh-mock` folder (zip deploy, or right-click > Publish in Visual Studio). Set `MockSidh__Count`
and the other settings there. Point the **test** platform's `Sidh__BaseUrl` at it. If you keep API Management in front,
make its operation forward to this service instead of returning a mock body.

## Moving to the real SIDH API

Only settings change on the platform:

| Setting | What to put |
|---|---|
| `Sidh__BaseUrl`, `Sidh__UsersPath` | The real API's address and path |
| `Sidh__ApiKey`, `Sidh__ApiKeyHeader` | Its key and header name (for example `Ocp-Apim-Subscription-Key` behind API Management) |
| `Sidh__OffsetParameter`, `Sidh__LimitParameter` | Only if it does not call them `offset` and `limit` |
| `Sidh__PageSize` | 500 (the default), or its maximum page size if smaller |
| `Sidh__ItemsProperty`, `Sidh__TotalProperty` | Only if its response wraps the list under names other than data/items/results/records and total/totalCount |

## Measured on a developer machine (18-Nov-2026), 1.2 lakh candidates

| Case | Requests | Time |
|---|---|---|
| Plain list, no total, no delay | 121 (120 pages + one empty page) | 1.2–1.7 s |
| With total (envelope), 200 ms delay per request | 120 (4 at a time) | 7.3 s (about 24 s one at a time) |
| One request without paging | 1 | 56 MB response |

The platform API held about 315 MB of memory with the list loaded. The candidate list sent to the browser (the push
dialog's picker) was 15 MB: that, and how often the list is re-read (`Sidh__CacheSeconds`, 30 s), are the next things
to change for 1.2 lakh candidates.
