using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs.Users;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Staff accounts: what each role may do with the lists that ship in appsettings.json, who may hand out which role,
    /// and the e-mailed "set your password" link. Saving and signing out are exercised against a real database.
    /// </summary>
    public class UserManagementTests
    {
        private const string Super = "Super Admin";
        private const string Key = "a-signing-key-used-only-in-this-test-0123456789";
        private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

        // ------------------------------------------------------------ the shipped role lists
        private static IConfiguration Shipped()
        {
            DirectoryInfo? dir = new(AppContext.BaseDirectory);
            while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "SIDH_Api", "appsettings.json")))
            {
                dir = dir.Parent;
            }

            Assert.NotNull(dir);
            return new ConfigurationBuilder().AddJsonFile(Path.Combine(dir.FullName, "SIDH_Api", "appsettings.json")).Build();
        }

        [Theory]
        [InlineData("Super Admin", "CampaignOperations,CandidateDirectory,ContentManagement,DataExport,DataProtection,Messaging,Reporting,UserManagement")]
        [InlineData("Admin", "CampaignOperations,CandidateDirectory,ContentManagement,DataExport,Messaging,Reporting,UserManagement")]
        [InlineData("Campaign Manager", "CampaignOperations,CandidateDirectory,ContentManagement,DataExport,Messaging,Reporting")]
        [InlineData("Supervisor", "DataExport,Reporting")]
        [InlineData("Auditor", "Reporting")]
        [InlineData("Agent", "")]
        [InlineData("API User", "")]
        public void Each_role_gets_exactly_what_was_agreed(string role, string expected)
        {
            IConfiguration config = Shipped();
            var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.Role, role) }, "test"));

            string allowed = string.Join(",", AccessPolicies.All
                .Where(p => ConfiguredRolesHandler.IsPermitted(config, user, p)).OrderBy(p => p, StringComparer.Ordinal));

            Assert.Equal(expected, allowed);
        }

        [Theory]
        [InlineData(typeof(CampaignSkipsController))]
        [InlineData(typeof(NumberFlagsController))]
        [InlineData(typeof(CandidatesController))]
        [InlineData(typeof(FormResponsesController))]
        public void Downloading_a_list_needs_the_download_right(Type controller)
        {
            var policies = controller.GetMethods()
                .Single(m => m.Name.StartsWith("Export", StringComparison.Ordinal))
                .GetCustomAttributes(typeof(AuthorizeAttribute), false).Cast<AuthorizeAttribute>().Select(a => a.Policy);

            Assert.Contains(AccessPolicies.DataExport, policies);
        }

        // ------------------------------------------------------------ who may give which role
        [Fact]
        public void A_super_admin_gives_every_offered_role_and_an_admin_only_the_ones_below()
        {
            Assert.Equal(new[] { Super, "Admin", "Campaign Manager", "Supervisor", "Auditor" },
                StaffRoles.AssignableBy(new[] { Super }, Super).Select(o => o.Name));
            Assert.Equal(new[] { "Campaign Manager", "Supervisor", "Auditor" },
                StaffRoles.AssignableBy(new[] { "Admin" }, Super).Select(o => o.Name));
        }

        [Theory]
        [InlineData(Super, Super, true)]
        [InlineData(Super, "Admin", true)]
        [InlineData("Admin", Super, false)]
        [InlineData("Admin", "Admin", false)]
        [InlineData("Admin", "Campaign Manager", true)]
        [InlineData("Admin", "Agent", true)]
        public void An_admin_cannot_touch_super_admins_or_other_admins(string actor, string target, bool expected) =>
            Assert.Equal(expected, StaffRoles.CanManage(new[] { actor }, new[] { target }, Super));

        [Fact]
        public void One_high_role_among_several_is_enough_to_protect_an_account() =>
            Assert.False(StaffRoles.CanManage(new[] { "Admin" }, new[] { "Auditor", "super admin" }, Super));

        // ------------------------------------------------------------ the e-mailed link
        [Fact]
        public void A_link_works_for_its_own_user_until_it_expires()
        {
            string placeholder = UserInvites.NewPlaceholder();
            string token = UserInvites.CreateToken(42, placeholder, Key, Now);

            Assert.True(UserInvites.TryReadUserId(token, out int userId));
            Assert.Equal(42, userId);
            Assert.True(UserInvites.IsValid(token, 42, placeholder, Key, Now.AddDays(2.9)));
            Assert.False(UserInvites.IsValid(token, 42, placeholder, Key, Now.AddDays(3)));
            Assert.False(UserInvites.IsValid(token, 43, placeholder, Key, Now));
            Assert.False(UserInvites.IsValid(token, 42, placeholder, Key + "x", Now));
            Assert.True(token.Length <= 200, "the set-password request accepts at most 200 characters");
        }

        [Fact]
        public void A_link_dies_when_a_password_is_set_or_a_new_link_is_sent()
        {
            string token = UserInvites.CreateToken(42, UserInvites.NewPlaceholder(), Key, Now);

            Assert.False(UserInvites.IsValid(token, 42, UserInvites.NewPlaceholder(), Key, Now));
            Assert.False(UserInvites.IsValid(token, 42, PasswordHasher.Hash("Some-Password-1"), Key, Now));
        }

        [Fact]
        public void A_link_cannot_be_moved_to_another_user_or_given_more_time()
        {
            string placeholder = UserInvites.NewPlaceholder();
            string[] parts = UserInvites.CreateToken(42, placeholder, Key, Now).Split('.');

            Assert.False(UserInvites.IsValid($"{parts[0]}.1.{parts[2]}.{parts[3]}", 1, placeholder, Key, Now));
            Assert.False(UserInvites.IsValid($"{parts[0]}.42.{long.Parse(parts[2]) + 9999}.{parts[3]}", 42, placeholder, Key, Now));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("inv1.")]
        [InlineData("inv1.42.99999999999.")]
        [InlineData("inv1.42.99999999999.zz")]
        [InlineData("inv1.-1.99999999999.AA")]
        public void Rubbish_is_refused(string? token) =>
            Assert.False(UserInvites.IsValid(token, 42, UserInvites.NewPlaceholder(), Key, Now));

        [Fact]
        public void Nobody_can_sign_in_before_choosing_a_password()
        {
            string placeholder = UserInvites.NewPlaceholder();

            Assert.True(UserInvites.IsPending(placeholder));
            Assert.False(PasswordHasher.Verify(placeholder, placeholder));
            Assert.False(PasswordHasher.Verify(string.Empty, placeholder));
            Assert.False(UserInvites.IsPending(PasswordHasher.Hash("Some-Password-1")));
        }

        // ------------------------------------------------------------ the form
        [Theory]
        [InlineData("test.one", true)]
        [InlineData("ab", false)]
        [InlineData("has space", false)]
        [InlineData("<b>x</b>", false)]
        public void A_username_has_no_spaces_or_markup(string userName, bool valid)
        {
            var request = new CreateUserRequest { UserName = userName, FullName = "Test One", Email = "one@example.com", Role = "Auditor" };

            Assert.Equal(valid, Validator.TryValidateObject(request, new ValidationContext(request), null, true));
        }
    }
}
