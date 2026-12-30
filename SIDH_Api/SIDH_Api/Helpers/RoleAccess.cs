using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Role-based access to the API.
    ///
    /// Until now every signed-in user could call every endpoint: roles existed in the database and
    /// in the token but were never checked. This adds the check without guessing who should be
    /// allowed to do what. Named policies cover the API; each has a list of allowed roles in
    /// configuration, and <b>a policy with no list lets any signed-in user through</b>, except for
    /// those in <see cref="ClosedUntilConfigured"/>. The lists for the roles on the Users page ship in
    /// appsettings.json; an App Service setting of the same name replaces a list (e.g. <c>Authorization__Roles__Reporting</c> =
    /// <c>Admin,Supervisor,Auditor</c>).
    ///
    /// Two safeguards against locking people out:
    ///  - a user holding the super-admin role (<c>Authorization:SuperRole</c>, default "Super Admin")
    ///    always passes every policy, so a mistyped list can never make an endpoint unreachable;
    ///  - which endpoint uses which policy is one table (<see cref="RoleAccessConvention"/>), not
    ///    scattered attributes, so it can be reviewed in one place and covered by a test that fails
    ///    when a new controller is added without a decision.
    /// </summary>
    public static class AccessPolicies
    {
        /// <summary>Reading the candidate directory (names, masked phone, state).</summary>
        public const string CandidateDirectory = "CandidateDirectory";

        /// <summary>Creating, changing, starting, stopping and pushing campaigns.</summary>
        public const string CampaignOperations = "CampaignOperations";

        /// <summary>Sending SMS, WhatsApp and IVRS messages and calls.</summary>
        public const string Messaging = "Messaging";

        /// <summary>Uploading, changing and deleting forms and SMS templates.</summary>
        public const string ContentManagement = "ContentManagement";

        /// <summary>Reading dashboards, statistics, logs, reports and form responses.</summary>
        public const string Reporting = "Reporting";

        /// <summary>
        /// Privacy administration: the retention purge, erasure of a person's records, legal holds and the deletion
        /// log. Unlike every other policy, <b>with no role list configured only the super-admin passes</b>, because
        /// these endpoints delete data and must never be open to every signed-in user by default.
        /// </summary>
        public const string DataProtection = "DataProtection";

        /// <summary>Adding, changing and deactivating staff accounts. Closed (super-admin only) with no list, like DataProtection.</summary>
        public const string UserManagement = "UserManagement";

        /// <summary>Downloading lists as files. Needed on top of the policy for reading the same list on screen.</summary>
        public const string DataExport = "DataExport";

        public static readonly string[] All =
        {
            CandidateDirectory, CampaignOperations, Messaging, ContentManagement, Reporting, DataProtection,
            UserManagement, DataExport,
        };

        /// <summary>Policies that are closed (super-admin only) until a role list is configured, instead of open.</summary>
        public static readonly string[] ClosedUntilConfigured = { DataProtection, UserManagement };

        /// <summary>The role that always passes. Overridable with Authorization:SuperRole.</summary>
        public const string DefaultSuperRole = "Super Admin";

        public static IServiceCollection AddSidhAccessPolicies(this IServiceCollection services)
        {
            services.AddAuthorization(options =>
            {
                foreach (string name in All)
                {
                    options.AddPolicy(name, policy => policy
                        .RequireAuthenticatedUser()
                        .AddRequirements(new ConfiguredRolesRequirement(name)));
                }
            });

            services.AddSingleton<IAuthorizationHandler, ConfiguredRolesHandler>();
            services.AddSingleton<IAuthorizationMiddlewareResultHandler, JsonForbiddenResultHandler>();
            services.Configure<MvcOptions>(options => options.Conventions.Add(new RoleAccessConvention()));
            return services;
        }
    }

    /// <summary>
    /// A refusal used to be an empty 403, which the front end could only show as "something went
    /// wrong". It now carries the same {success, message} body as every other API answer. The
    /// message says nothing about which role or policy was needed. Every other outcome (success,
    /// 401) is left to the default handler of the framework.
    /// </summary>
    public sealed class JsonForbiddenResultHandler : IAuthorizationMiddlewareResultHandler
    {
        public const string Message = "You do not have permission to do this.";

        private readonly AuthorizationMiddlewareResultHandler _default = new();

        public async Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, PolicyAuthorizationResult authorizeResult)
        {
            if (authorizeResult.Forbidden && !context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { success = false, message = Message, data = (object?)null });
                return;
            }

            await _default.HandleAsync(next, context, policy, authorizeResult);
        }
    }

    /// <summary>Satisfied when the user holds a role configured for the named policy (or no list is configured).</summary>
    public sealed class ConfiguredRolesRequirement : IAuthorizationRequirement
    {
        public ConfiguredRolesRequirement(string policyName) => PolicyName = policyName;

        public string PolicyName { get; }
    }

    public sealed class ConfiguredRolesHandler : AuthorizationHandler<ConfiguredRolesRequirement>
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<ConfiguredRolesHandler> _logger;

        public ConfiguredRolesHandler(IConfiguration configuration, ILogger<ConfiguredRolesHandler> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, ConfiguredRolesRequirement requirement)
        {
            // Fails by default; only the branch below succeeds.
            if (IsPermitted(_configuration, context.User, requirement.PolicyName))
            {
                context.Succeed(requirement);
            }
            else if (context.User.Identity?.IsAuthenticated == true)
            {
                // Who was refused and by which policy; nothing about what they asked for.
                _logger.LogWarning(
                    "Access refused: user {UserId} holds none of the roles allowed for policy {Policy}.",
                    context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "unknown", requirement.PolicyName);
            }

            return Task.CompletedTask;
        }

        /// <summary>
        /// The one place that decides whether a user passes a policy, so the API and the answer it
        /// gives the front end (<c>GET api/auth/access</c>) cannot disagree. Fails unless the user
        /// is signed in; with no list configured any signed-in user passes (except for the policies in
        /// <see cref="AccessPolicies.ClosedUntilConfigured"/>); the super-admin role always passes.
        /// </summary>
        public static bool IsPermitted(IConfiguration configuration, ClaimsPrincipal user, string policyName)
        {
            if (user.Identity?.IsAuthenticated != true)
            {
                return false;
            }

            string[] allowed = AllowedRoles(configuration, policyName);

            string superRole = SuperRole(configuration);

            string[] held = user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToArray();
            bool isSuper = held.Any(r => string.Equals(r, superRole, StringComparison.OrdinalIgnoreCase));

            if (allowed.Length == 0)
            {
                // No list configured: any signed-in user, as before, EXCEPT for the policies that delete data,
                // which stay closed to everyone but the super-admin until someone deliberately opens them.
                return isSuper || !AccessPolicies.ClosedUntilConfigured.Contains(policyName);
            }

            return isSuper || held.Any(r => allowed.Contains(r, StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>The name of the role that always passes.</summary>
        public static string SuperRole(IConfiguration configuration) =>
            configuration["Authorization:SuperRole"] is { Length: > 0 } configured ? configured : AccessPolicies.DefaultSuperRole;

        /// <summary>
        /// The roles allowed for a policy. Accepts a comma/semicolon separated string (convenient
        /// as a single App Service setting) or an array (Authorization:Roles:Policy:0, :1 ...).
        /// </summary>
        public static string[] AllowedRoles(IConfiguration configuration, string policyName)
        {
            IConfigurationSection section = configuration.GetSection($"Authorization:Roles:{policyName}");
            IEnumerable<string> values = !string.IsNullOrWhiteSpace(section.Value)
                ? section.Value.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries)
                : section.Get<string[]>() ?? Array.Empty<string>();

            return values.Select(v => v.Trim()).Where(v => v.Length > 0).ToArray();
        }
    }

    /// <summary>
    /// The single table that says which policy guards which controller: reads (GET, HEAD, OPTIONS)
    /// use the first, everything else the second. A null means "signed in is enough".
    ///
    /// Written as endpoint metadata, so [AllowAnonymous] on an action (the candidate form pages
    /// and the webhooks) still wins, exactly as it does for a plain [Authorize].
    /// </summary>
    public sealed class RoleAccessConvention : IApplicationModelConvention
    {
        /// <summary>Controller name (without the "Controller" suffix) -> (policy for reads, policy for changes).</summary>
        public static readonly IReadOnlyDictionary<string, (string? Read, string? Write)> Table =
            new Dictionary<string, (string?, string?)>(StringComparer.OrdinalIgnoreCase)
            {
                ["Campaigns"] = (AccessPolicies.Reporting, AccessPolicies.CampaignOperations),
                ["Dashboard"] = (AccessPolicies.Reporting, AccessPolicies.Reporting),
                // These POSTs are queries (they take a filter body), so they are reads.
                ["FormResponses"] = (AccessPolicies.Reporting, AccessPolicies.Reporting),
                // Listing forms and templates needs no more than reading campaigns does; the candidate's own pages are anonymous.
                ["Forms"] = (AccessPolicies.Reporting, AccessPolicies.ContentManagement),
                ["SmsTemplates"] = (AccessPolicies.Reporting, AccessPolicies.ContentManagement),
                ["Ivrs"] = (AccessPolicies.Reporting, AccessPolicies.Messaging),
                ["Sms"] = (AccessPolicies.Reporting, AccessPolicies.Messaging),
                ["WhatsApp"] = (AccessPolicies.Reporting, AccessPolicies.Messaging),
                ["Sidh"] = (AccessPolicies.CandidateDirectory, AccessPolicies.CandidateDirectory),
                // The NSDC candidate sync: its status is counts only (reporting); starting a sync needs candidate access.
                ["NsdcSync"] = (AccessPolicies.Reporting, AccessPolicies.CandidateDirectory),
                // The do-not-contact list: seeing it needs reporting access, changing it needs campaign access.
                ["Suppressions"] = (AccessPolicies.Reporting, AccessPolicies.CampaignOperations),
                // Numbers to fix (wrong-number flags): the same split as the do-not-contact list.
                ["NumberFlags"] = (AccessPolicies.Reporting, AccessPolicies.CampaignOperations),
                // Skipped candidates of a campaign: reference IDs and reasons; read only (the export too).
                ["CampaignSkips"] = (AccessPolicies.Reporting, AccessPolicies.Reporting),
                // The Candidates page: the same kind of list across campaigns; read only (the export needs DataExport too).
                ["Candidates"] = (AccessPolicies.Reporting, AccessPolicies.Reporting),
                // Retention purge, erasure, legal holds and the deletion log: every endpoint, read or change, needs
                // the data-protection policy, which is closed to all but the super-admin until configured.
                ["Retention"] = (AccessPolicies.DataProtection, AccessPolicies.DataProtection),
                // One person's consent history, for rights requests: reference IDs and purposes, so the same privacy-administration policy.
                ["Consent"] = (AccessPolicies.DataProtection, AccessPolicies.DataProtection),
                // Looking up and correcting one person's submitted answers: privacy administration.
                ["Corrections"] = (AccessPolicies.DataProtection, AccessPolicies.DataProtection),
                // How often one person was contacted, and on which channels: a read, like the recipient lists.
                ["ContactHistory"] = (AccessPolicies.Reporting, AccessPolicies.Reporting),
                // The analytics dashboard: aggregated counts only, like the existing dashboard.
                ["Analytics"] = (AccessPolicies.Reporting, AccessPolicies.Reporting),
                // Staff accounts: administrators only, for reads too (the list holds names and e-mail addresses).
                ["Users"] = (AccessPolicies.UserManagement, AccessPolicies.UserManagement),
            };

        /// <summary>
        /// Controllers deliberately outside the table, each for a stated reason. A controller that is
        /// in neither list fails the coverage test, so a new one cannot slip in unconsidered.
        /// </summary>
        public static readonly IReadOnlySet<string> Exempt = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Auth",            // sign-in, MFA and password flows have their own rules
            "States",          // reference data every screen needs
            "Tracking",        // candidate-facing, authorised by the link token
            "MetaWebhook",     // provider callbacks, authorised by their own secret or signature
            "SmartfloWebhook",  // call events from the Smartflo dialer, authorised by a shared secret
            "TataSmsWebhook",   // SMS delivery callbacks from Tata Tele, authorised by a shared secret
            "TataWhatsAppWebhook", // WhatsApp status callbacks and replies from Tata Tele, authorised by a shared secret
        };

        private static readonly HashSet<string> ReadMethods = new(StringComparer.OrdinalIgnoreCase) { "GET", "HEAD", "OPTIONS" };

        public void Apply(ApplicationModel application)
        {
            foreach (ControllerModel controller in application.Controllers)
            {
                if (!Table.TryGetValue(controller.ControllerName, out var policies))
                {
                    continue;
                }

                foreach (ActionModel action in controller.Actions)
                {
                    foreach (SelectorModel selector in action.Selectors)
                    {
                        string[] methods = selector.ActionConstraints
                            .OfType<HttpMethodActionConstraint>()
                            .SelectMany(c => c.HttpMethods)
                            .ToArray();

                        // No declared method: treat as a change, the stricter reading.
                        bool isRead = methods.Length > 0 && methods.All(ReadMethods.Contains);
                        string? policy = isRead ? policies.Read : policies.Write;
                        if (policy is not null)
                        {
                            selector.EndpointMetadata.Add(new AuthorizeAttribute { Policy = policy });
                        }
                    }
                }
            }
        }
    }
}
