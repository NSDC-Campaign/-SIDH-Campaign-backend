using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;
using Serilog;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Email;
using SIDH_Api.Integrations.Dialer;
using SIDH_Api.Integrations.Nsdc;
using SIDH_Api.Integrations.Smartflo;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using SIDH_Api.Services.Providers.Sms;
using SIDH_Api.Services.Providers.WhatsApp;
using SIDH_Api.Services.Providers.Ivrs;

var builder = WebApplication.CreateBuilder(args);

// Configure Serilog
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .CreateLogger();
builder.Host.UseSerilog(); // Use Serilog for logging

// set connection string
builder.Services.AddDbContext<SidhContext>(options =>
        options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection"),
            // Retry Azure SQL's brief faults (failover, a paused database resuming, a slow connection open) instead of
            // failing the request. Blocks with their own transaction run through CreateExecutionStrategy().
            sql => sql.ExecutionStrategy(dependencies => new SqlRetryStrategy(dependencies)))
        .AddInterceptors(new HashGroupInterceptor()));

// Bind JWT settings and register auth services.
builder.Services.Configure<JwtSettings>(builder.Configuration.GetSection("Jwt"));
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<ISessionValidator, SessionValidator>();
builder.Services.AddScoped<IDashboardService, DashboardService>();
// The audit trail records where each action came from, so it needs the current request.
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<ISuppressionService, SuppressionService>();
builder.Services.AddScoped<INumberFlagService, NumberFlagService>();

// Retention purge, erasure by reference ID and legal holds. Everything is OFF until Retention__Enabled and the
// periods are set (Docs/Compliance/SIDH-PRIV-02); the scheduled run needs Retention__Schedule__Enabled as well.
builder.Services.Configure<RetentionSettings>(builder.Configuration.GetSection("Retention"));
builder.Services.AddScoped<IDataRetentionService, DataRetentionService>();

// Campaign rules: with Campaigns__RequireLawfulBasis=true a campaign whose lawful basis is still "NotStated" cannot run.
builder.Services.Configure<CampaignRulesSettings>(builder.Configuration.GetSection("Campaigns"));

// Consent evidence: append-only events with a hash chain (Scripts/2026-10-21_ConsentRecords.sql).
builder.Services.AddScoped<IConsentService, ConsentService>();

// Correction of a person's submitted answers, with the old and new value kept (Scripts/2026-10-23_ResponseCorrections.sql).
builder.Services.AddScoped<ICorrectionService, CorrectionService>();

// How often one person was contacted, per channel and campaign (read-only, audited).
builder.Services.AddScoped<IContactHistoryService, ContactHistoryService>();
builder.Services.AddScoped<IAnalyticsService, AnalyticsService>();
builder.Services.AddHostedService<RetentionBackgroundService>();
builder.Services.AddScoped<ICampaignService, CampaignService>();
builder.Services.AddScoped<ICampaignExecutionService, CampaignExecutionService>();
builder.Services.AddScoped<ISmsCampaignSender, SmsCampaignSender>();
// Background sending: Send SMS records a run; the worker sends it in batches (CampaignRuns section).
builder.Services.Configure<CampaignRunSettings>(builder.Configuration.GetSection("CampaignRuns"));
builder.Services.AddScoped<ICampaignRunService, CampaignRunService>();
builder.Services.AddScoped<ICampaignSmsFileService, CampaignSmsFileService>();
builder.Services.AddHostedService<CampaignRunWorker>();
// One audience resolver shared by every channel (dialer push, WhatsApp, SMS).
builder.Services.AddScoped<ICampaignAudienceService, CampaignAudienceService>();
builder.Services.AddScoped<ICampaignRecipientService, CampaignRecipientService>();
builder.Services.AddScoped<ICampaignSkipService, CampaignSkipService>();
builder.Services.AddScoped<ICandidateSearchService, CandidateSearchService>();
// Excel downloads of the lists: row limit in the Export section, one large export at a time.
builder.Services.Configure<SIDH_Api.Services.Exports.ExportSettings>(builder.Configuration.GetSection("Export"));
builder.Services.AddSingleton<SIDH_Api.Services.Exports.IListExporter, SIDH_Api.Services.Exports.ListExporter>();
builder.Services.AddScoped<IFormService, FormService>();
builder.Services.AddScoped<IFormResponseService, FormResponseService>();
builder.Services.AddScoped<IStateService, StateService>();
builder.Services.AddScoped<ISmsTemplateService, SmsTemplateService>();
builder.Services.AddSingleton<ITemplateRenderer, TemplateRenderer>();
builder.Services.AddSingleton<IFormLinkProtector, FormLinkProtector>();
builder.Services.Configure<AppSettings>(builder.Configuration.GetSection("App"));
builder.Services.Configure<FormStorageSettings>(builder.Configuration.GetSection("Forms"));

// SIDH candidate directory: read candidates from the external SIDH REST API. The
// base URL + endpoint come from configuration, so the mock can be swapped for the
// real API by changing only appsettings. With no BaseUrl configured, a dev stub is
// used. Sidh__Source=Nsdc reads the candidates synced from NSDC instead; any other value stops the start-up.
builder.Services.Configure<SidhSettings>(builder.Configuration.GetSection("Sidh"));
var sidhSettings = builder.Configuration.GetSection("Sidh").Get<SidhSettings>();
if (sidhSettings?.SourceProblem is string sourceProblem)
{
    throw new InvalidOperationException(sourceProblem);
}

if (sidhSettings is { UsesNsdc: true })
{
    // Sidh__Source=Nsdc: candidates from dbo.NsdcCandidates, filled by the quarterly NSDC sync (below). The list is held
    // in memory (NsdcCandidateStore) and read again only after a sync has finished.
    builder.Services.AddSingleton<NsdcCandidateStore>();
    builder.Services.AddScoped<ISidhCandidateService, NsdcCandidateService>();
    builder.Services.AddHostedService<SidhCandidateRefresher>();
}
else if (sidhSettings is null || string.IsNullOrWhiteSpace(sidhSettings.BaseUrl))
{
    builder.Services.AddScoped<ISidhCandidateService, StubSidhCandidateService>();
}
else
{
    builder.Services.AddHttpClient<ISidhCandidateService, SidhCandidateService>(client =>
    {
        client.BaseAddress = new Uri(sidhSettings.BaseUrl.TrimEnd('/') + "/");
        // Per request: the list is read in pages (Sidh:PageSize), each with this much time.
        client.Timeout = TimeSpan.FromSeconds(sidhSettings.TimeoutSeconds > 0 ? sidhSettings.TimeoutSeconds : 30);
        if (!string.IsNullOrWhiteSpace(sidhSettings.ApiKey))
        {
            client.DefaultRequestHeaders.Add(string.IsNullOrWhiteSpace(sidhSettings.ApiKeyHeader) ? "X-Api-Key" : sidhSettings.ApiKeyHeader, sidhSettings.ApiKey);
        }
    });

    // Keeps the candidate list warm (read at start-up and before it runs out), so nobody waits for the full read.
    builder.Services.AddHostedService<SidhCandidateRefresher>();
}

// NSDC PMKVY Certified Candidates API: a quarterly sync (and "Sync now") copies every record into dbo.NsdcCandidates,
// with names and phone numbers encrypted under Candidates__EncryptionKey. The URL and keys are App Service settings
// (NsdcApi__Url, NsdcApi__SecretKey, NsdcApi__AesKey). The worker idles until they are set and the tables exist.
builder.Services.Configure<NsdcApiSettings>(builder.Configuration.GetSection("NsdcApi"));
builder.Services.Configure<CandidateDataSettings>(builder.Configuration.GetSection("Candidates"));
builder.Services.AddSingleton<ICandidateDataProtector, CandidateDataProtector>();
builder.Services.AddHttpClient<INsdcApiClient, NsdcApiClient>(client =>
{
    // Each call has its own time limit (NsdcApi:TimeoutSeconds); this is only the outer bound.
    client.Timeout = TimeSpan.FromMinutes(10);
});
builder.Services.AddScoped<INsdcSyncService, NsdcSyncService>();
builder.Services.AddHostedService<NsdcSyncWorker>();

// Agent-assisted campaigns: candidate data (phone plus personalized form links) is pushed to the outbound dialer.
builder.Services.AddScoped<IDialerPushService, DialerPushService>();

// Smartflo (Tata Tele Business): lead lists and bulk leads over its REST API, and call events back by webhook.
builder.Services.Configure<DialerSettings>(builder.Configuration.GetSection("Dialer"));
builder.Services.Configure<SmartfloSettings>(builder.Configuration.GetSection("Smartflo"));
var smartfloSettings = builder.Configuration.GetSection("Smartflo").Get<SmartfloSettings>() ?? new SmartfloSettings();
builder.Services.AddSingleton<SmartfloTokenCache>();
builder.Services.AddHttpClient<SmartfloApi>(client =>
{
    client.BaseAddress = new Uri(smartfloSettings.BaseUrl.TrimEnd('/') + "/");
    client.Timeout = TimeSpan.FromSeconds(smartfloSettings.TimeoutSeconds > 0 ? smartfloSettings.TimeoutSeconds : 30);
});
builder.Services.AddScoped<SmartfloDialerClient>();
builder.Services.AddScoped<IDialerCampaignDirectory, SmartfloDialerCampaigns>();
builder.Services.AddScoped<IDialerClient>(sp => sp.GetRequiredService<SmartfloDialerClient>());
builder.Services.AddScoped<ISmartfloCallEventService, SmartfloCallEventService>();

// IHttpClientFactory, for the gateways that call their API over HTTP.
builder.Services.AddHttpClient();

// SMS module: provider abstraction (register one ISmsProvider per gateway),
// a resolver that selects the active provider, and the SMS orchestration service.
builder.Services.Configure<SmsGatewaySettings>(builder.Configuration.GetSection("Sms"));
builder.Services.Configure<TwilioSettings>(builder.Configuration.GetSection("Twilio"));
builder.Services.AddScoped<ISmsProvider, DefaultSmsProvider>();
builder.Services.AddScoped<ISmsProvider, TwilioSmsProvider>();
// Tata Tele Omni SMS (DLT templates by name). Key and webhook secret: App Service settings TataSms__ApiKey and
// TataSms__WebhookSecret (Key Vault references), never appsettings.json.
builder.Services.Configure<TataSmsSettings>(builder.Configuration.GetSection("TataSms"));
builder.Services.AddScoped<ISmsProvider, TataSmsProvider>();
// Tata Tele bulk SMS by Excel file ("TataBulk"). Client ID and secret: App Service settings TataBulkSms__ClientId and
// TataBulkSms__Secret (Key Vault references), never appsettings.json. Redirects are not followed: a redirected upload
// would lose its answer.
builder.Services.Configure<TataBulkSmsSettings>(builder.Configuration.GetSection("TataBulkSms"));
builder.Services.AddSingleton<TataBulkTokenCache>();
builder.Services.AddHttpClient(TataBulkSmsProvider.ProviderName)
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddScoped<ISmsProvider, TataBulkSmsProvider>();
builder.Services.AddScoped<ITataSmsTemplates, TataSmsTemplates>();
builder.Services.AddScoped<ISmsProviderResolver, SmsProviderResolver>();
builder.Services.AddScoped<ISmsService, SmsService>();

// WhatsApp Business module: provider abstraction, resolver, and orchestration service.
builder.Services.Configure<WhatsAppGatewaySettings>(builder.Configuration.GetSection("WhatsApp"));
builder.Services.Configure<MetaWhatsAppSettings>(builder.Configuration.GetSection("MetaWhatsApp"));
builder.Services.AddScoped<IWhatsAppProvider, DefaultWhatsAppProvider>();
builder.Services.AddScoped<IWhatsAppProvider, MetaWhatsAppProvider>();
// Tata Tele Omni WhatsApp (approved templates by name). Token and webhook secret: App Service settings
// TataWhatsApp__ApiKey and TataWhatsApp__WebhookSecret (Key Vault references), never appsettings.json.
builder.Services.Configure<TataWhatsAppSettings>(builder.Configuration.GetSection("TataWhatsApp"));
builder.Services.AddScoped<IWhatsAppProvider, TataWhatsAppProvider>();
builder.Services.AddScoped<IWhatsAppProviderResolver, WhatsAppProviderResolver>();
builder.Services.AddScoped<IWhatsAppService, WhatsAppService>();

// IVRS module: provider abstraction, resolver, and orchestration service.
builder.Services.AddScoped<IIvrsProvider, DefaultIvrsProvider>();
builder.Services.AddScoped<IIvrsProviderResolver, IvrsProviderResolver>();
builder.Services.AddScoped<IIvrsService, IvrsService>();

// E-mail: password-reset links are sent from a Zoho Mail mailbox over authenticated,
// encrypted SMTP. Unconfigured = nothing is sent and the failure is logged.
builder.Services.Configure<EmailSettings>(builder.Configuration.GetSection("Email"));
builder.Services.AddScoped<IEmailSender, ZohoSmtpEmailSender>();

// Two-step verification (TOTP authenticator app). Off for everyone until a user enrols
// or Mfa:Enforce is switched on; see MfaSettings for the deployment order.
builder.Services.Configure<MfaSettings>(builder.Configuration.GetSection("Mfa"));
builder.Services.AddSingleton<IMfaSecretProtector, MfaSecretProtector>();
builder.Services.AddScoped<IMfaService, MfaService>();

// API keys and secrets stored in the CommunicationProviders table are encrypted at rest. Rows still in
// clear keep working until `dotnet SIDH_Api.dll --encrypt-provider-secrets` is run once.
builder.Services.Configure<ProviderSecretsSettings>(builder.Configuration.GetSection("Providers"));
builder.Services.AddSingleton<IProviderSecretProtector, ProviderSecretProtector>();

// CORS. Origins come from configuration so a new environment never needs a code
// change — which is what tempts someone into a wildcard. Credentials are NOT
// allowed: authentication is a bearer token in the Authorization header, so no
// cookie ever rides along, and a permissive origin cannot be leveraged into an
// authenticated cross-origin read (assessment finding 10).
//
// Deliberately NOT AllowAnyOrigin, and deliberately not reflecting the request's
// Origin header back. Methods and headers are limited to what the SPA actually
// uses rather than left open.
const string AngularCorsPolicy = "AllowAngularClient";
//
// The fallback when Cors:AllowedOrigins is not configured is the production SPA
// only. The local development origin (http://localhost:4200) is added in the
// Development environment alone, so a deployed API never trusts a page served from
// a developer's machine. To allow another origin in a deployed environment, set
// Cors__AllowedOrigins__0, __1 … as App Service settings.
string[] allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? (builder.Environment.IsDevelopment()
        ? new[] { "https://www.nsdcpmkvy4.in", "http://localhost:4200" }
        : new[] { "https://www.nsdcpmkvy4.in" });

// Request headers the SPA actually sends. Configurable because a hardcoded list
// fails one header at a time, at runtime, in the browser console — which is
// exactly how 'ngrok-skip-browser-warning' was missed: an interceptor adds it to
// EVERY request so the tunnel returns the API response instead of its warning
// page, and omitting it blocked every call.
//
// Note this list is a tidiness control, not a security boundary: restricting
// Access-Control-Allow-Headers only constrains browsers, and anything not using
// one can send whatever headers it likes. The security of this policy is in the
// origin allowlist and the absence of AllowCredentials, both above.
string[] allowedHeaders = builder.Configuration.GetSection("Cors:AllowedHeaders").Get<string[]>()
    ?? new[] { "Authorization", "Content-Type", "Accept", "X-Requested-With", "ngrok-skip-browser-warning" };

builder.Services.AddCors(options =>
{
    options.AddPolicy(AngularCorsPolicy, policy =>
        policy.WithOrigins(allowedOrigins)
            .WithHeaders(allowedHeaders)
            .WithMethods("GET", "POST", "PUT", "DELETE", "PATCH", "OPTIONS")
            // Lets the website read the name of a downloaded file.
            .WithExposedHeaders("Content-Disposition")
            .SetPreflightMaxAge(TimeSpan.FromMinutes(10)));
});

// Application-level throttling for the brute-force and denial-of-service findings.
builder.Services.AddSidhRateLimiting();

// Real client address behind Azure's front end. Rate limiting and the audit trail
// key on the caller's address, and the left-most X-Forwarded-For entry is whatever
// the caller chose to send. ForwardLimit = 1 makes the middleware take only the
// entry Azure's front end itself appended (the right-most one), so a spoofed header
// cannot mint a fresh rate-limit bucket per request.
//
// Known proxies are cleared because Azure's front-end addresses are not a fixed
// list; that is only safe because ForwardLimit = 1 means a forged value further
// left in the header is never read. If another proxy (Front Door, a CDN) is ever
// placed in front of the API, set ForwardedHeaders__ForwardLimit to the number of
// proxy hops, otherwise every caller will appear to come from that proxy.
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor;
    options.ForwardLimit = builder.Configuration.GetValue("ForwardedHeaders:ForwardLimit", 1);
    options.KnownProxies.Clear();
    options.KnownIPNetworks.Clear();
});

// JWT bearer authentication
var jwtSettings = builder.Configuration.GetSection("Jwt").Get<JwtSettings>()
    ?? throw new InvalidOperationException("Missing 'Jwt' configuration section.");

// With the secrets gone from appsettings.json, a machine that has not been given its own key would
// otherwise fail on the first request with "IDX10703: key length is zero", which says nothing about
// the cause. Production is left to SecurityConfigurationGuard, which runs at start-up and lists every
// missing setting at once; everywhere else (Development, Staging) a missing key is fatal here, because
// the API can neither issue nor check a token without it.
if (string.IsNullOrWhiteSpace(jwtSettings.Key) && !builder.Environment.IsProduction())
{
    throw new InvalidOperationException(
        "Jwt:Key is not configured, so the API cannot sign or validate sign-in tokens. "
        + "On a developer machine, run these once in the SIDH_Api project folder: "
        + "dotnet user-secrets set \"Jwt:Key\" \"<any 32+ character value>\"  and  "
        + "dotnet user-secrets set \"App:LinkEncryptionKey\" \"<Base64 of 32 random bytes>\"  "
        + "(see Docs/Secrets-Rotation-Runbook.md, section 8). On a server, set the App Service "
        + "settings Jwt__Key and App__LinkEncryptionKey instead.");
}

builder.Services
    .AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidAudience = jwtSettings.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.Key)),
            ClockSkew = TimeSpan.Zero
        };

        options.Events = new JwtBearerEvents
        {
            // A JWT proves only that we issued it and that it has not expired. It
            // cannot know the user logged out, was displaced by a newer sign-in, or
            // went idle — so every request also checks the session behind the token.
            // Without this, logout only deletes the client's copy and the token keeps
            // working (assessment findings 5 and 7).
            OnTokenValidated = async context =>
            {
                var sessions = context.HttpContext.RequestServices.GetRequiredService<ISessionValidator>();
                if (!await sessions.IsSessionActiveAsync(context.Principal!, context.HttpContext.RequestAborted))
                {
                    context.Fail("This session is no longer active.");
                }
            },

            // Answer an auth failure in the app's own JSON envelope rather than an
            // empty body, so the SPA needs no special case and no server detail
            // leaks in the response (finding 15).
            OnChallenge = async context =>
            {
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    message = "Your session has ended. Please sign in again.",
                    data = (object?)null,
                });
            },
        };
    });

// Authorization. The named role policies are inert until Authorization:Roles:<Policy> is set
// (no list = any signed-in user), so deploying this changes nothing by itself; see RoleAccess.cs.
builder.Services.AddSidhAccessPolicies();

// Add services to the container.

// Times are stored in UTC and leave the API marked as UTC, so the browser shows them in Indian time.
builder.Services.AddControllers().AddUtcJsonTimes();

// JSON responses are sent compressed (ResponseCompression:Enabled); sign-in and token responses never are.
builder.Services.AddSidhResponseCompression(builder.Configuration);

// Server-side validation (assessment finding 8, "Poor Input Field Validation").
// [ApiController] already rejects a request whose DataAnnotations fail, but it
// answers with a ProblemDetails document — a different shape from every other
// response, and one that repeats the offending values back to the caller. This
// returns the app's standard envelope with the field messages only, so the SPA
// needs no special case and nothing is echoed that was not already sent.
builder.Services.Configure<Microsoft.AspNetCore.Mvc.ApiBehaviorOptions>(options =>
{
    // Stop MVC turning 4xx results into RFC-9110 ProblemDetails. That document
    // carries a traceId and framework metadata, and it bypasses the envelope every
    // other response uses — a malformed content type was answering with raw
    // ProblemDetails until this was set. Suppressed here so UseStatusCodePages
    // renders those codes instead (assessment finding 15).
    options.SuppressMapClientErrors = true;

    options.InvalidModelStateResponseFactory = context =>
    {
        // The JSON input formatter records deserialiser failures under the JSON
        // path that broke ("$.token"), and bakes the parser's own text into the
        // message — byte offsets, line numbers, CLR expectations. Measured on a
        // truncated body: "Expected depth to be zero at the end of the JSON
        // payload … Path: $.token | LineNumber: 0 | BytePositionInLine: 10".
        //
        // A body that could not be parsed has no fields worth reporting on, so one
        // such key means the whole response falls back to the generic message.
        // Filtering on Error.Exception does NOT work here — the formatter leaves
        // it null and puts the detail in ErrorMessage.
        bool unparseable = context.ModelState.Keys.Any(k => k.StartsWith('$'));

        string[] errors = unparseable
            ? Array.Empty<string>()
            : context.ModelState
                .Where(entry => entry.Value?.Errors.Count > 0)
                .SelectMany(entry => entry.Value!.Errors.Select(e => e.ErrorMessage))
                .Where(message => !string.IsNullOrWhiteSpace(message))
                .Distinct()
                .ToArray();

        return new BadRequestObjectResult(new
        {
            success = false,
            message = errors.Length > 0 ? string.Join(" ", errors) : "The request could not be understood.",
            data = (object?)null,
        });
    };
});

// Bound request bodies. An unbounded body is a cheap way to exhaust memory, and
// nothing this API accepts is large — the biggest is a form template, capped at
// 2 MB by HtmlFormValidator (assessment finding 2).
builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = 4 * 1024 * 1024;
    options.ValueLengthLimit = 4 * 1024 * 1024;
});
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();
// Add Swagger services
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Enter the JWT access token (without the 'Bearer' prefix)."
    });

    options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecuritySchemeReference("Bearer", document),
            new List<string>()
        }
    });
});

var app = builder.Build();

// Before anything is served: refuse to run on a placeholder or under-strength
// secret. A forged-token weakness is invisible at runtime and would defeat every
// other control in this pipeline, so it is checked here rather than trusted.
SecurityConfigurationGuard.Validate(app.Configuration, app.Environment, app.Logger);

// Maintenance command: show what the retention purge would delete, or run it, then exit.
//   dotnet SIDH_Api.dll --run-retention            counts only (dry run)
//   dotnet SIDH_Api.dll --run-retention --apply    deletes (needs Retention__Enabled=true and the periods set)
// The web server is never started. Prints counts only.
if (args.Contains("--run-retention"))
{
    using IServiceScope scope = app.Services.CreateScope();
    var retention = scope.ServiceProvider.GetRequiredService<IDataRetentionService>();
    bool apply = args.Contains("--apply");
    SIDH_Api.DTOs.Retention.PurgeReport report = await retention.RunPurgeAsync(apply, userId: null);

    Console.WriteLine(report.Applied
        ? "Retention purge APPLIED."
        : apply ? "Retention is not enabled (Retention__Enabled): dry run only, nothing deleted." : "Dry run: nothing deleted.");
    Console.WriteLine($"Active legal holds: {report.ActiveHolds}");
    foreach (SIDH_Api.DTOs.Retention.PurgeDataSetResult set in report.DataSets)
    {
        Console.WriteLine($"  {set.DataSet,-28} months {set.Months,3}  eligible {set.Eligible,7}  held {set.Held,5}  deleted {set.Deleted,7}  {set.Note}");
    }

    return;
}

// One-off maintenance command: encrypt provider credentials that are still stored in clear, then exit.
// Idempotent, prints counts only. Run from the deployed folder (Kudu) or locally with
// `dotnet run -- --encrypt-provider-secrets`. The web server is never started.
if (args.Contains("--encrypt-provider-secrets"))
{
    using IServiceScope scope = app.Services.CreateScope();
    try
    {
        ProviderSecretMigration.Result result = await ProviderSecretMigration.EncryptAllAsync(
            scope.ServiceProvider.GetRequiredService<SidhContext>(),
            scope.ServiceProvider.GetRequiredService<IProviderSecretProtector>());

        Console.WriteLine(
            $"Provider credentials: {result.ValuesEncrypted} encrypted in {result.RowsChanged} row(s); "
            + $"{result.AlreadyEncrypted} were already encrypted; {result.RowsExamined} row(s) examined.");
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine(ex.Message);
        Environment.ExitCode = 1;
    }

    return;
}

// The same job as a setting, for a host where running a command is awkward (Azure App Service):
// set Providers__EncryptExistingOnStartup=true, restart, check the log line, then REMOVE the setting.
// A failure is logged and the application carries on with the credentials as they are.
if (app.Configuration.GetValue<bool>("Providers:EncryptExistingOnStartup"))
{
    using IServiceScope scope = app.Services.CreateScope();
    try
    {
        ProviderSecretMigration.Result result = await ProviderSecretMigration.EncryptAllAsync(
            scope.ServiceProvider.GetRequiredService<SidhContext>(),
            scope.ServiceProvider.GetRequiredService<IProviderSecretProtector>());

        app.Logger.LogInformation(
            "Provider credentials encrypted at start-up: {Values} value(s) in {Rows} row(s); {Already} already encrypted. "
            + "Remove the setting Providers__EncryptExistingOnStartup.",
            result.ValuesEncrypted, result.RowsChanged, result.AlreadyEncrypted);
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Encrypting provider credentials at start-up failed; carrying on with the stored values.");
    }
}

// Configure the HTTP request pipeline.

// First of all, so every later middleware (rate limiting, request logging, audit)
// sees the real client address rather than Azure's front end.
app.UseForwardedHeaders();

// Compresses JSON responses (except those carrying secrets); before anything that writes a response.
app.UseSidhResponseCompression(app.Configuration);

// Global safety net: registered right after, so it wraps every other middleware.
// Any exception that isn't already caught (by a controller/service) lands
// here — logged with full context instead of surfacing as a bare, empty 500,
// and the client always gets the app's standard JSON envelope, never a raw
// stack trace. This does not replace targeted try/catch where a method needs
// to degrade gracefully (e.g. continue a batch after one item fails) — it's
// the backstop for everything else.
app.UseExceptionHandler(errorApp =>
{
    errorApp.Run(async context =>
    {
        var feature = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();

        // Just after a restart the candidate list is still being read (a minute or two): a plain "try again shortly".
        if (feature?.Error is CandidatesLoadingException loading)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter = "60";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsJsonAsync(new { success = false, message = loading.Message, data = (object?)null });
            return;
        }

        if (feature is not null)
        {
            app.Logger.LogError(
                feature.Error,
                "Unhandled exception on {Method} {Path}.",
                context.Request.Method,
                LogRedaction.Path(context.Request.Path));
        }

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            success = false,
            message = "An unexpected error occurred.",
            data = (object?)null,
        });
    });
});

// Turns a bare framework status code (400, 404, 405, 415 …) into the same JSON
// envelope every other response uses. Without this the client gets an empty body
// — or, on some hosts, a default server error page that advertises the stack
// (assessment finding 15, "Improper Error Handling"). Messages are deliberately
// generic: the detail is in the logs, not the response.
app.UseStatusCodePages(async context =>
{
    HttpResponse response = context.HttpContext.Response;

    // Anything that already wrote a body (the exception handler, the rate limiter,
    // the auth challenge) owns its response — do not overwrite it.
    if (response.HasStarted)
    {
        return;
    }

    response.ContentType = "application/json";
    await response.WriteAsJsonAsync(new
    {
        success = false,
        message = response.StatusCode switch
        {
            StatusCodes.Status400BadRequest => "The request could not be understood.",
            StatusCodes.Status401Unauthorized => "Authentication is required.",
            StatusCodes.Status403Forbidden => "You do not have access to this resource.",
            StatusCodes.Status404NotFound => "The requested resource was not found.",
            StatusCodes.Status405MethodNotAllowed => "That method is not supported for this resource.",
            StatusCodes.Status415UnsupportedMediaType => "That content type is not supported.",
            StatusCodes.Status429TooManyRequests => "Too many requests. Please wait a moment and try again.",
            _ => "The request could not be completed.",
        },
        data = (object?)null,
    });
});

// Browser-level protections: clickjacking, MIME sniffing, referrer leakage
// (findings 11 and 12).
app.UseMiddleware<SecurityHeadersMiddleware>();

// Logs every request (method, path, status code, elapsed time) — a complete,
// audit-friendly access trail independent of whether the request succeeded.
//
// The path is logged through LogRedaction, not as-is. A candidate's form link is a bearer
// credential carried in the URL path, so logging the raw path wrote a working link for
// every form that was opened into a file kept for over a year. The standard RequestPath
// property is replaced by SafePath in the message; text log sinks print only the message.
app.UseSerilogRequestLogging(options =>
{
    options.MessageTemplate = "HTTP {RequestMethod} {SafePath} responded {StatusCode} in {Elapsed:0.0000} ms";
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
        diagnosticContext.Set("SafePath", LogRedaction.Path(httpContext.Request.Path));
});

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.UseSwagger();     // Serves the OpenAPI document in Swagger format
    app.UseSwaggerUI();   // Interactive UI
}

else
{
    // Strict-Transport-Security: tells the browser to reach this origin over HTTPS
    // only, closing the plaintext first request that a redirect alone still allows
    // (finding 12, and the transport half of finding 3). Production only — an HSTS
    // policy cached against localhost makes local HTTP development impossible.
    app.UseHsts();
}

app.UseHttpsRedirection();

app.UseCors(AngularCorsPolicy);

// Before authentication, so an unauthenticated flood is rejected without the cost
// of validating a token and hitting the session table for each attempt.
app.UseRateLimiter();

app.UseAuthentication();

// Second throttling stage: now the caller is known, give each signed-in user their
// own allowance (see RateLimitPolicies.UseSidhPerUserRateLimiting).
app.UseSidhPerUserRateLimiting();

app.UseAuthorization();

app.MapControllers();

app.Run();
