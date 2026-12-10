using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// What the front end is told about the user's access (it hides what the API would refuse),
    /// and the body of a refusal. The rule itself is covered in <see cref="ConfiguredRolesHandlerTests"/>.
    /// </summary>
    public class AccessEndpointTests
    {
        private static IConfiguration Config(Dictionary<string, string?>? values = null) =>
            new ConfigurationBuilder().AddInMemoryCollection(values ?? new()).Build();

        private static ClaimsPrincipal User(params string[] roles)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "7") };
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        }

        private static Dictionary<string, bool> Ask(IConfiguration config, ClaimsPrincipal user)
        {
            var controller = new AuthController(Substitute.For<IAuthService>(), config)
            {
                ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } },
            };

            var ok = Assert.IsType<OkObjectResult>(controller.Access());
            JsonElement body = JsonSerializer.SerializeToElement(ok.Value);
            Assert.True(body.GetProperty("success").GetBoolean());
            return body.GetProperty("data").GetProperty("policies").EnumerateObject()
                .ToDictionary(p => p.Name, p => p.Value.GetBoolean());
        }

        [Fact]
        public void Every_policy_is_reported_and_all_pass_while_no_list_is_configured_except_the_ones_that_delete_data()
        {
            Dictionary<string, bool> answer = Ask(Config(), User("Agent"));

            Assert.Equal(AccessPolicies.All.OrderBy(x => x), answer.Keys.OrderBy(x => x));
            foreach ((string policy, bool allowed) in answer)
            {
                // The data-protection policy is closed to everyone but the super-admin until it is configured.
                Assert.Equal(!AccessPolicies.ClosedUntilConfigured.Contains(policy), allowed);
            }

            Assert.False(answer[AccessPolicies.DataProtection]);
        }

        [Fact]
        public void Only_the_policies_the_role_is_listed_for_are_reported_as_allowed()
        {
            IConfiguration config = Config(new()
            {
                ["Authorization:Roles:Reporting"] = "Agent,Admin",
                ["Authorization:Roles:CandidateDirectory"] = "Admin",
                ["Authorization:Roles:Messaging"] = "Admin",
            });

            Dictionary<string, bool> answer = Ask(config, User("Agent"));

            Assert.True(answer[AccessPolicies.Reporting]);
            Assert.False(answer[AccessPolicies.CandidateDirectory]);
            Assert.False(answer[AccessPolicies.Messaging]);
            Assert.True(answer[AccessPolicies.CampaignOperations]);   // no list: still open
            Assert.True(answer[AccessPolicies.ContentManagement]);
        }

        [Fact]
        public void The_answer_always_matches_what_the_api_enforces()
        {
            IConfiguration config = Config(new()
            {
                ["Authorization:Roles:Reporting"] = "Auditor",
                ["Authorization:Roles:Messaging"] = "Admin;Supervisor",
            });

            foreach (string role in new[] { "Agent", "Auditor", "Supervisor", "Admin", "Super Admin" })
            {
                ClaimsPrincipal user = User(role);
                Dictionary<string, bool> answer = Ask(config, user);
                foreach (string policy in AccessPolicies.All)
                {
                    Assert.Equal(ConfiguredRolesHandler.IsPermitted(config, user, policy), answer[policy]);
                }
            }
        }

        [Fact]
        public void The_super_admin_is_reported_as_allowed_everywhere()
        {
            IConfiguration config = Config(new() { ["Authorization:Roles:Reporting"] = "Nobody" });

            Assert.All(Ask(config, User("Super Admin")).Values, Assert.True);
        }

        [Fact]
        public async Task A_refusal_carries_a_json_message_and_no_detail_about_the_policy()
        {
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();
            bool nextCalled = false;

            await new JsonForbiddenResultHandler().HandleAsync(
                _ => { nextCalled = true; return Task.CompletedTask; },
                context,
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(),
                PolicyAuthorizationResult.Forbid());

            Assert.False(nextCalled);
            Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);

            context.Response.Body.Position = 0;
            string json = await new StreamReader(context.Response.Body).ReadToEndAsync(TestContext.Current.CancellationToken);
            JsonElement body = JsonDocument.Parse(json).RootElement;
            Assert.False(body.GetProperty("success").GetBoolean());
            Assert.Equal(JsonForbiddenResultHandler.Message, body.GetProperty("message").GetString());
            foreach (string policy in AccessPolicies.All)
            {
                Assert.DoesNotContain(policy, json);
            }
        }

        [Fact]
        public async Task A_permitted_request_still_reaches_the_endpoint()
        {
            var context = new DefaultHttpContext();
            bool nextCalled = false;

            await new JsonForbiddenResultHandler().HandleAsync(
                _ => { nextCalled = true; return Task.CompletedTask; },
                context,
                new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build(),
                PolicyAuthorizationResult.Success());

            Assert.True(nextCalled);
        }
    }
}
