using System.Reflection;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ActionConstraints;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    public class ConfiguredRolesHandlerTests
    {
        private static IConfiguration Config(Dictionary<string, string?>? values = null) =>
            new ConfigurationBuilder().AddInMemoryCollection(values ?? new()).Build();

        private static ClaimsPrincipal User(bool authenticated, params string[] roles)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "7") };
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
            return new ClaimsPrincipal(authenticated ? new ClaimsIdentity(claims, "test") : new ClaimsIdentity());
        }

        private static async Task<bool> Allowed(IConfiguration config, ClaimsPrincipal user, string policy = AccessPolicies.Reporting)
        {
            var requirement = new ConfiguredRolesRequirement(policy);
            var context = new AuthorizationHandlerContext(new[] { requirement }, user, null);
            await new ConfiguredRolesHandler(config, NullLogger<ConfiguredRolesHandler>.Instance).HandleAsync(context);
            return context.HasSucceeded;
        }

        [Fact]
        public async Task With_no_list_configured_any_signed_in_user_passes_as_before()
        {
            Assert.True(await Allowed(Config(), User(true)));
            Assert.True(await Allowed(Config(), User(true, "Agent")));
        }

        [Fact]
        public async Task An_anonymous_caller_never_passes_even_with_no_list()
        {
            Assert.False(await Allowed(Config(), User(false)));
        }

        [Fact]
        public async Task With_a_list_only_the_listed_roles_pass_case_insensitively()
        {
            IConfiguration config = Config(new() { ["Authorization:Roles:Reporting"] = "Admin,Auditor" });

            Assert.True(await Allowed(config, User(true, "Admin")));
            Assert.True(await Allowed(config, User(true, "auditor")));
            Assert.True(await Allowed(config, User(true, "Agent", "Auditor")));
            Assert.False(await Allowed(config, User(true, "Agent")));
            Assert.False(await Allowed(config, User(true)));
        }

        [Fact]
        public async Task The_super_admin_always_passes_so_a_typo_cannot_lock_everyone_out()
        {
            IConfiguration config = Config(new() { ["Authorization:Roles:Reporting"] = "NoSuchRoleTypedByMistake" });

            Assert.True(await Allowed(config, User(true, "Super Admin")));
            Assert.False(await Allowed(config, User(true, "Admin")));
        }

        [Fact]
        public async Task The_super_role_name_can_be_changed()
        {
            IConfiguration config = Config(new()
            {
                ["Authorization:Roles:Reporting"] = "Auditor",
                ["Authorization:SuperRole"] = "Owner",
            });

            Assert.True(await Allowed(config, User(true, "Owner")));
            Assert.False(await Allowed(config, User(true, "Super Admin")));
        }

        [Fact]
        public async Task Roles_may_be_given_as_an_array_too()
        {
            IConfiguration config = Config(new()
            {
                ["Authorization:Roles:Messaging:0"] = "Campaign Manager",
                ["Authorization:Roles:Messaging:1"] = "Supervisor",
            });

            Assert.True(await Allowed(config, User(true, "Supervisor"), AccessPolicies.Messaging));
            Assert.False(await Allowed(config, User(true, "Agent"), AccessPolicies.Messaging));
        }

        [Fact]
        public async Task A_list_on_one_policy_does_not_affect_another()
        {
            IConfiguration config = Config(new() { ["Authorization:Roles:Messaging"] = "Admin" });

            Assert.False(await Allowed(config, User(true, "Agent"), AccessPolicies.Messaging));
            Assert.True(await Allowed(config, User(true, "Agent"), AccessPolicies.Reporting));
        }

        [Theory]
        [InlineData("")]
        [InlineData(" , ; ")]
        public async Task A_blank_or_separator_only_value_counts_as_no_list(string value)
        {
            IConfiguration config = Config(new() { ["Authorization:Roles:Reporting"] = value });

            Assert.True(await Allowed(config, User(true, "Agent")));
        }
    }

    public class RoleAccessConventionTests
    {
        private sealed class SampleController { }

        private static ControllerModel Controller(string name, params (string Name, string[] Methods)[] actions)
        {
            var controller = new ControllerModel(typeof(SampleController).GetTypeInfo(), Array.Empty<object>())
            {
                ControllerName = name,
            };
            foreach ((string actionName, string[] methods) in actions)
            {
                var action = new ActionModel(typeof(SampleController).GetMethod(nameof(object.ToString))!, Array.Empty<object>())
                {
                    ActionName = actionName,
                };
                var selector = new SelectorModel();
                if (methods.Length > 0)
                {
                    selector.ActionConstraints.Add(new HttpMethodActionConstraint(methods));
                }
                action.Selectors.Add(selector);
                controller.Actions.Add(action);
            }
            return controller;
        }

        private static string?[] PoliciesOn(ControllerModel controller) =>
            controller.Actions
                .Select(a => a.Selectors[0].EndpointMetadata.OfType<AuthorizeAttribute>().SingleOrDefault()?.Policy)
                .ToArray();

        private static void Apply(params ControllerModel[] controllers)
        {
            var model = new ApplicationModel();
            foreach (var c in controllers) model.Controllers.Add(c);
            new RoleAccessConvention().Apply(model);
        }

        [Fact]
        public void Reads_and_changes_get_different_policies()
        {
            ControllerModel campaigns = Controller("Campaigns",
                ("List", new[] { "GET" }), ("Create", new[] { "POST" }), ("Update", new[] { "PUT" }),
                ("Remove", new[] { "DELETE" }), ("Probe", new[] { "HEAD" }));
            Apply(campaigns);

            Assert.Equal(
                new[] { AccessPolicies.Reporting, AccessPolicies.CampaignOperations, AccessPolicies.CampaignOperations,
                        AccessPolicies.CampaignOperations, AccessPolicies.Reporting },
                PoliciesOn(campaigns));
        }

        [Fact]
        public void An_action_with_no_declared_method_is_treated_as_a_change()
        {
            ControllerModel campaigns = Controller("Campaigns", ("Odd", Array.Empty<string>()));
            Apply(campaigns);

            Assert.Equal(AccessPolicies.CampaignOperations, PoliciesOn(campaigns)[0]);
        }

        [Fact]
        public void Forms_and_templates_need_reporting_to_read_and_content_management_to_change()
        {
            ControllerModel forms = Controller("Forms", ("List", new[] { "GET" }), ("Upload", new[] { "POST" }));
            Apply(forms);

            Assert.Equal(new string?[] { AccessPolicies.Reporting, AccessPolicies.ContentManagement }, PoliciesOn(forms));
        }

        [Fact]
        public void The_directory_is_gated_for_every_method()
        {
            ControllerModel sidh = Controller("Sidh", ("Candidates", new[] { "GET" }));
            Apply(sidh);

            Assert.Equal(AccessPolicies.CandidateDirectory, PoliciesOn(sidh)[0]);
        }

        [Fact]
        public void A_controller_not_in_the_table_is_left_alone()
        {
            ControllerModel states = Controller("States", ("List", new[] { "GET" }));
            Apply(states);

            Assert.Null(PoliciesOn(states)[0]);
        }

        // ------------------------------------------------------------------ coverage
        [Fact]
        public void Every_controller_is_either_in_the_access_table_or_exempt_for_a_stated_reason()
        {
            string[] controllers = typeof(RoleAccessConvention).Assembly.GetTypes()
                .Where(t => typeof(ControllerBase).IsAssignableFrom(t) && !t.IsAbstract)
                .Select(t => t.Name.EndsWith("Controller", StringComparison.Ordinal) ? t.Name[..^"Controller".Length] : t.Name)
                .ToArray();

            Assert.NotEmpty(controllers);
            string[] undecided = controllers
                .Where(c => !RoleAccessConvention.Table.ContainsKey(c) && !RoleAccessConvention.Exempt.Contains(c))
                .ToArray();

            Assert.True(undecided.Length == 0,
                "These controllers have no role-access decision. Add each to RoleAccessConvention.Table or, with a reason, to Exempt: "
                + string.Join(", ", undecided));
        }

        [Fact]
        public void The_table_only_names_policies_that_exist()
        {
            foreach (var (controller, (read, write)) in RoleAccessConvention.Table)
            {
                foreach (string? policy in new[] { read, write }.Where(p => p is not null))
                {
                    Assert.True(AccessPolicies.All.Contains(policy!), $"{controller} uses unknown policy {policy}");
                }
            }
        }

        [Fact]
        public void The_table_and_the_exemptions_do_not_overlap()
        {
            foreach (string controller in RoleAccessConvention.Table.Keys)
            {
                Assert.DoesNotContain(controller, RoleAccessConvention.Exempt);
            }
        }
    }
}
