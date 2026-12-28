using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Retention purge, erasure and legal holds: the rules that do not need a database. The deletion itself is
    /// exercised against a real database in the live checks recorded with the release.
    /// </summary>
    public class RetentionRuleTests
    {
        private static readonly DateTime Now = new(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);

        [Fact]
        public void A_period_of_zero_means_the_data_is_never_purged()
        {
            Assert.Null(DataRetentionService.Cutoff(Now, 0));
            Assert.Null(DataRetentionService.Cutoff(Now, -5));
        }

        [Theory]
        [InlineData(12, 2025, 10, 20)]
        [InlineData(24, 2024, 10, 20)]
        [InlineData(1, 2026, 9, 20)]
        public void The_cutoff_is_that_many_months_before_now(int months, int year, int month, int day)
        {
            Assert.Equal(new DateTime(year, month, day, 12, 0, 0, DateTimeKind.Utc), DataRetentionService.Cutoff(Now, months));
        }

        [Fact]
        public void The_subject_hash_is_stable_short_and_ignores_case_and_spaces_but_not_the_value()
        {
            string a = DataRetentionService.SubjectHash("SIDH005");

            Assert.Equal(16, a.Length);
            Assert.Matches("^[0-9a-f]{16}$", a);
            Assert.Equal(a, DataRetentionService.SubjectHash("  sidh005 "));
            Assert.NotEqual(a, DataRetentionService.SubjectHash("SIDH006"));
            Assert.DoesNotContain("sidh005", a, StringComparison.OrdinalIgnoreCase);
        }

        [Theory]
        [InlineData(10, 21, 2026, 10, 20)]   // before the hour: later today
        [InlineData(22, 21, 2026, 10, 21)]   // after the hour: tomorrow
        [InlineData(21, 21, 2026, 10, 21)]   // exactly on the hour: the next one, not a repeat
        public void The_daily_run_is_at_the_next_occurrence_of_the_hour(int nowHour, int runHour, int year, int month, int day)
        {
            DateTime now = new(2026, 10, 20, nowHour, 0, 0, DateTimeKind.Utc);

            DateTime next = RetentionBackgroundService.NextRun(now, runHour);

            Assert.Equal(new DateTime(year, month, day, runHour, 0, 0, DateTimeKind.Utc), next);
            Assert.True(next > now);
        }

        [Fact]
        public void An_out_of_range_hour_is_clamped_and_never_loops()
        {
            DateTime next = RetentionBackgroundService.NextRun(Now, 99);

            Assert.Equal(23, next.Hour);
            Assert.True(next > Now);
        }
    }

    public class RetentionDefaultsTests
    {
        private static string BaseSettingsPath()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "SIDH_Api", "appsettings.json")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return Path.Combine(dir!, "SIDH_Api", "appsettings.json");
        }

        [Fact]
        public void The_shipped_settings_delete_nothing_until_someone_turns_it_on()
        {
            using JsonDocument doc = JsonDocument.Parse(
                File.ReadAllText(BaseSettingsPath()),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            JsonElement retention = doc.RootElement.GetProperty("Retention");

            Assert.False(retention.GetProperty("Enabled").GetBoolean());
            Assert.False(retention.GetProperty("Schedule").GetProperty("Enabled").GetBoolean());
            foreach (JsonProperty months in retention.GetProperty("Months").EnumerateObject())
            {
                Assert.True(months.Value.GetInt32() == 0, $"Retention:Months:{months.Name} must ship as 0 (never purge).");
            }
        }

        [Fact]
        public void A_missing_section_means_everything_is_off_too()
        {
            var settings = new RetentionSettings();

            Assert.False(settings.Enabled);
            Assert.False(settings.Schedule.Enabled);
            Assert.Equal(0, settings.Months.FormResponses + settings.Months.CampaignRecipients + settings.Months.MessageLogs
                            + settings.Months.ApiLogs + settings.Months.AuditLogs);
        }
    }

    public class DataProtectionPolicyTests
    {
        private static IConfiguration Config(Dictionary<string, string?>? values = null) =>
            new ConfigurationBuilder().AddInMemoryCollection(values ?? new()).Build();

        private static ClaimsPrincipal User(params string[] roles)
        {
            var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, "7") };
            claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));
            return new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));
        }

        [Fact]
        public void The_purge_and_erasure_policy_is_closed_to_everyone_but_the_super_admin_by_default()
        {
            IConfiguration none = Config();

            Assert.False(ConfiguredRolesHandler.IsPermitted(none, User("Admin"), AccessPolicies.DataProtection));
            Assert.False(ConfiguredRolesHandler.IsPermitted(none, User(), AccessPolicies.DataProtection));
            Assert.True(ConfiguredRolesHandler.IsPermitted(none, User("Super Admin"), AccessPolicies.DataProtection));
        }

        [Fact]
        public void Naming_a_role_opens_it_to_that_role_and_the_super_admin_only()
        {
            IConfiguration config = Config(new() { ["Authorization:Roles:DataProtection"] = "Data Protection Officer" });

            Assert.True(ConfiguredRolesHandler.IsPermitted(config, User("Data Protection Officer"), AccessPolicies.DataProtection));
            Assert.True(ConfiguredRolesHandler.IsPermitted(config, User("Super Admin"), AccessPolicies.DataProtection));
            Assert.False(ConfiguredRolesHandler.IsPermitted(config, User("Admin"), AccessPolicies.DataProtection));
        }

        [Fact]
        public void The_policies_that_neither_delete_data_nor_manage_users_still_default_to_open()
        {
            IConfiguration none = Config();

            foreach (string policy in AccessPolicies.All.Except(AccessPolicies.ClosedUntilConfigured))
            {
                Assert.True(ConfiguredRolesHandler.IsPermitted(none, User("Agent"), policy), $"{policy} must stay open by default.");
            }
        }

        [Fact]
        public void Every_retention_endpoint_needs_the_data_protection_policy_for_reads_and_changes()
        {
            Assert.True(RoleAccessConvention.Table.TryGetValue("Retention", out var policies));
            Assert.Equal(AccessPolicies.DataProtection, policies.Read);
            Assert.Equal(AccessPolicies.DataProtection, policies.Write);
        }

        [Fact]
        public void The_retention_service_and_job_are_registered_in_the_service_layer()
        {
            Assert.Contains(typeof(DataRetentionService).GetInterfaces(), i => i == typeof(IDataRetentionService));
            Assert.Equal(typeof(Microsoft.Extensions.Hosting.BackgroundService), typeof(RetentionBackgroundService).BaseType);
        }
    }
}
