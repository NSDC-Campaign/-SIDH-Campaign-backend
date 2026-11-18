# Ozonetel WhatsApp Integration - Flow Verification

## Summary
✅ WhatsApp API only calls when campaign channel = `WhatsApp`  
✅ New channel `AgentAssisted` added for agent-assisted form filling  
✅ Three channels now selectable: SMS, WhatsApp, AgentAssisted  

---

## Flow: Campaign → WhatsApp Send → Ozonetel API

### 1. Campaign Creation
- Select channel: **"WhatsApp"** (or SMS, or AgentAssisted)
- Set template name and language

### 2. Campaign Execution (ExecuteCampaignRequest)
**Route:** `POST /api/campaigns/{id}/execute`

```csharp
// CampaignExecutionService.ExecuteAsync() - line ~101-107
if (Is(channel, CampaignChannel.AgentAssisted))
{
    return Fail("Use /push-to-ozonetel endpoint instead.");
}
if (!Is(channel, CampaignChannel.Sms) && 
    !Is(channel, CampaignChannel.WhatsApp) && 
    !Is(channel, CampaignChannel.Ivrs))
{
    return Fail("Only SMS, WhatsApp and IVRS campaigns send communications.");
}
```

**Channel Routing (line ~143-153):**
```csharp
if (Is(channel, CampaignChannel.Sms))
{
    await ExecuteSmsAsync(...);  // SMS provider
}
else if (Is(channel, CampaignChannel.WhatsApp))
{
    await ExecuteWhatsAppAsync(...);  // ⬅️ WhatsApp provider
}
else // IVRS
{
    await ExecuteIvrsAsync(...);  // IVRS provider
}
```

### 3. WhatsApp Execution (ExecuteWhatsAppAsync)
**Only executes when channel = "WhatsApp"**

- Resolves candidates from SIDH
- Creates/reuses recipient (secure token)
- **Mints form-link code** per recipient via `IFormLinkProtector.Protect()`
- Renders template parameters ({{FormLink}}, {{CandidateName}}, etc.)
- Calls `IWhatsAppService.SendAsync()` for each candidate

### 4. WhatsApp Service Send
**File:** `Services/WhatsAppService.cs` - `SendAsync()` method

```csharp
// Mint form-link code (new in this implementation)
string? formLinkCode = await EnsureFormLinkCodeAsync(
    campaign.CampaignId, recipient.ReferenceId, campaign.Channel, cancellationToken);

// Create provider message
WhatsAppProviderResult result = await resolved.Provider.SendAsync(
    new WhatsAppProviderMessage
    {
        MobileNumber = mobileNumber!,
        TemplateName = request.TemplateName,
        LanguageCode = request.LanguageCode,
        Parameters = request.Parameters,
        ReferenceId = recipient.ReferenceId,
        Token = recipient.Token,
        FormLinkCode = formLinkCode,  // ⬅️ New field
    },
    resolved.Configuration,
    cancellationToken);
```

### 5. Provider Resolution
**File:** `Services/Providers/WhatsApp/WhatsAppProviderResolver.cs`

```csharp
// Resolves active provider from database or config
// Default: WhatsApp:Provider = "Ozonetel" (in appsettings.json)
IWhatsAppProvider provider = ResolveByName(configuration?.ProviderName);
// → Returns OzonetelWhatsAppProvider instance
```

### 6. Ozonetel WhatsApp Send
**File:** `Services/Providers/WhatsApp/OzonetelWhatsAppProvider.cs` - `SendAsync()`

```csharp
// Validate credentials (from config or CommunicationProvider row override)
string apiKey = configuration?.ApiKey ?? _settings.ApiKey;  // Empty in config, set via env vars
string kookooId = configuration?.ApiSecret ?? _settings.KookooId;

// Build payload (matches curl from Ozonetel docs)
object payload = new
{
    recipient = new { id = "919992727486" },  // SIDH-resolved number
    kookoo_id = "OZNTLWA:918069808457",       // From KookooId setting
    type = "template",
    header = new { ... },  // Optional image header
    template = new
    {
        name = "nsdc",                     // Template name
        language = "en",                   // Template language
        parameters = new { ... },          // Body parameters ({{1}}, {{2}}, etc.)
        buttonParameters = new[] {         // Dynamic URL button
            new
            {
                type = "button",
                index = 0,
                sub_type = "url",
                parameters = new[] { 
                    new { type = "text", text = "ENCODED_FORM_LINK_CODE" }  // ⬅️ FormLinkCode
                }
            }
        }
    }
};

// POST to Ozonetel API
HttpResponseMessage response = await client.PostAsJsonAsync(
    "/whatsApp_API/v1/WhatsAppSendOzone/reply", payload, cancellationToken);

// Log response and return success/failure
```

---

## Channels: All Supported vs. Selectable

| Channel | Type | Execution | Push to Ozonetel | Create New |
|---------|------|-----------|------------------|-----------|
| SMS | Communication | ✅ `ExecuteSmsAsync()` | N/A | ✅ Selectable |
| WhatsApp | Communication | ✅ `ExecuteWhatsAppAsync()` | N/A | ✅ Selectable |
| **AgentAssisted** | **Ozonetel Agent** | ❌ Fails with "Use /push-to-ozonetel" | ✅ `/push-to-ozonetel` | ✅ **Selectable** (NEW) |
| IVRS | Communication | ✅ `ExecuteIvrsAsync()` | N/A | ❌ Legacy only |
| Form | N/A | ❌ Not executable | N/A | ❌ Legacy only |

---

## New AgentAssisted Channel

**Purpose:** Represents campaigns where Ozonetel agents call candidates and fill forms on their behalf.

**Flow:**
1. Create campaign with channel = `"AgentAssisted"`
2. Push to Ozonetel via `POST /api/campaigns/{id}/push-to-ozonetel`
3. Ozonetel receives candidate phone + agent-URL
4. When agent calls and connects, the agent-URL opens the form
5. Agent fills form by asking candidate questions

**If you try to execute AgentAssisted via `/execute`:**
```
❌ Error: "AgentAssisted campaigns are not executed here. 
   Push the campaign to Ozonetel via the /push-to-ozonetel endpoint instead."
```

---

## Form Link Code Storage

### Lifecycle
1. **First send (any channel):** 
   - `EnsureFormLinkCodeAsync()` mints: `Protect(campaignId, refId, channel, isAgent=false)`
   - Stores in `CampaignRecipient.FormLinkCode`
   
2. **Retry:** 
   - Reuses stored code (no re-minting, so link stays stable)
   
3. **Form submission:** 
   - Tracking endpoint resolves link via `FormLinkProtector.TryUnprotect()`
   - Reconciles to campaign + reference + channel

### Where Used
- **WhatsApp:** URL button parameter (Ozonetel template fills prefix)
- **SMS/IVRS:** Substituted as `{{FormLink}}` in template
- **AgentAssisted:** Agent URL when pushing to Ozonetel

---

## Configuration (appsettings.json + Environment Variables)

### Local Development
```bash
# Set credentials via user-secrets (NOT in appsettings.json)
dotnet user-secrets set OzonetelWhatsApp:ApiKey <key>
dotnet user-secrets set OzonetelWhatsApp:KookooId <id>
dotnet user-secrets set Ozonetel:ApiKey <key>
dotnet user-secrets set Ozonetel:UserName <username>
```

### Production
```
App Service → Configuration → Application settings:
  OzonetelWhatsApp__ApiKey = <key>
  OzonetelWhatsApp__KookooId = <id>
  Ozonetel__ApiKey = <key>
  Ozonetel__UserName = <username>
```

### appsettings.json (SAFE)
```json
{
  "WhatsApp": {
    "Provider": "Ozonetel"  // Active gateway for all WhatsApp sends
  },
  "OzonetelWhatsApp": {
    "BaseUrl": "https://in1-ccaaspro.ozonetel.com",
    "SendPath": "/whatsApp_API/v1/WhatsAppSendOzone/reply",
    "ApiKey": "",  // ⬅️ EMPTY in config, set via env vars
    "KookooId": "",  // ⬅️ EMPTY in config, set via env vars
    "HeaderImageUrl": "https://ozonetel.com/...",
    "UrlButtonIndex": 0,
    "DefaultCountryCode": "91"
  }
}
```

---

## Verification: WhatsApp API Only Calls When Channel = WhatsApp

### Test Case 1: SMS Campaign
```
POST /api/campaigns/execute
{
  "campaignId": 1,
  "channel": "SMS",  // ← SMS, not WhatsApp
  "templateName": null,
  "referenceIds": ["REF001"]
}

→ Routes to ExecuteSmsAsync()
→ Uses SmsService (NOT WhatsAppService)
→ Ozonetel WhatsApp API is NOT called ✅
```

### Test Case 2: WhatsApp Campaign
```
POST /api/campaigns/execute
{
  "campaignId": 2,
  "channel": "WhatsApp",  // ← WhatsApp
  "templateName": "nsdc",
  "languageCode": "en",
  "parameters": ["Use {{FormLink}} to apply"],
  "referenceIds": ["REF002"]
}

→ Routes to ExecuteWhatsAppAsync()
→ Calls WhatsAppService.SendAsync()
→ Provider resolver selects OzonetelWhatsAppProvider
→ OzonetelWhatsAppProvider.SendAsync() is called
→ Posts to https://in1-ccaaspro.ozonetel.com/whatsApp_API/v1/WhatsAppSendOzone/reply ✅
```

### Test Case 3: AgentAssisted Campaign (Execution Rejected)
```
POST /api/campaigns/execute
{
  "campaignId": 3,
  "channel": "AgentAssisted",  // ← Agent-assisted, NOT executable here
  "referenceIds": ["REF003"]
}

→ Validation check at line 101-107 in CampaignExecutionService
→ Returns 400 error:
   "AgentAssisted campaigns are not executed here. 
    Push the campaign to Ozonetel via the /push-to-ozonetel endpoint instead."
→ Ozonetel WhatsApp API is NOT called ✅
→ Use /api/campaigns/3/push-to-ozonetel instead
```

### Test Case 4: AgentAssisted Campaign (Push to Ozonetel)
```
POST /api/campaigns/3/push-to-ozonetel
{
  "referenceIds": ["REF003"]
}

→ Routes to OzonetelCampaignService.PushAsync()
→ Calls IOzonetelClient.UploadBatchAsync() (CloudAgent API, NOT WhatsApp API)
→ Posts to https://in1-ccaas-api.ozonetel.com/cloudAgentRestAPI/...
→ Ozonetel WhatsApp API is NOT called ✅
```

---

## Summary: Request → Provider Selection → API Call

| Channel | Endpoint | Service | Provider | API Endpoint |
|---------|----------|---------|----------|----------|
| SMS | `/execute` | SmsService | Msg91SmsProvider / TwilioSmsProvider | SMS gateway |
| **WhatsApp** | **`/execute`** | **WhatsAppService** | **OzonetelWhatsAppProvider** | **Ozonetel WhatsApp** |
| AgentAssisted | `/push-to-ozonetel` | OzonetelCampaignService | IOzonetelClient | Ozonetel CloudAgent |
| IVRS | `/execute` | IvrsService | IvrsProvider | IVRS gateway |

**Verification:** WhatsApp provider is ONLY selected and called when:
1. Campaign channel = `"WhatsApp"` ✅
2. Execution route = `/execute` (not `/push-to-ozonetel`) ✅
3. Provider resolver = OzonetelWhatsAppProvider ✅

---

## Files Modified

- `Helpers/CampaignChannel.cs` — Added `AgentAssisted` constant and made it selectable
- `Services/CampaignExecutionService.cs` — Added validation for AgentAssisted, routes WhatsApp to executor
- `Services/WhatsAppService.cs` — Added form-link code minting and FormLinkCode parameter passing
- `Services/Providers/WhatsApp/WhatsAppProviderModels.cs` — Added `FormLinkCode` field to `WhatsAppProviderMessage`
- `Services/Providers/WhatsApp/OzonetelWhatsAppProvider.cs` — New Ozonetel WhatsApp provider
- `Services/Providers/WhatsApp/OzonetelWhatsAppSettings.cs` — New Ozonetel WhatsApp settings
- `Program.cs` — Registered OzonetelWhatsAppProvider and OzonetelWhatsAppSettings
- `appsettings.json` — Added OzonetelWhatsApp section (credentials empty, set via env vars)
