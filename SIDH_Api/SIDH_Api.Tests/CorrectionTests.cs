using SIDH_Api.Controllers;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;
using static SIDH_Api.Helpers.CorrectionRules;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Correcting a person's submitted answers: what may be changed, that the old value is kept, and that the endpoints
    /// are closed to everyone but the privacy administrators. Saving, the legal-hold refusal and the cascade on erasure
    /// are exercised against a real database in the live checks recorded with the release.
    /// </summary>
    public class CorrectionTests
    {
        private static readonly string[] Known = { "Age", "Gender", "Comments", "Consent" };

        private static Dictionary<string, string?> Current() => new()
        {
            ["Age"] = "29",
            ["Gender"] = "Male",
            ["Comments"] = null,
        };

        private static Plan Plan(params (string Field, string? Value)[] changes) =>
            Build(changes.Select(c => new Requested(c.Field, c.Value)).ToList(), Current(), Known);

        [Fact]
        public void A_changed_answer_is_planned_with_its_old_and_new_value()
        {
            Plan plan = Plan(("Age", "31"));

            Assert.Null(plan.Error);
            Planned change = Assert.Single(plan.Changes);
            Assert.Equal(("Age", "29", "31"), (change.Field, change.OldValue, change.NewValue));
        }

        [Fact]
        public void A_field_name_matches_ignoring_case_and_uses_the_stored_spelling()
        {
            Plan plan = Plan(("gender", "Female"));

            Assert.Null(plan.Error);
            Assert.Equal("Gender", Assert.Single(plan.Changes).Field);
        }

        [Fact]
        public void An_empty_answer_can_be_filled_in()
        {
            Plan plan = Plan(("Comments", "  Needs a call back  "));

            Assert.Null(plan.Error);
            Planned change = Assert.Single(plan.Changes);
            Assert.Null(change.OldValue);
            Assert.Equal("Needs a call back", change.NewValue);
        }

        [Fact]
        public void An_answer_the_person_left_out_can_be_filled_in_if_the_form_has_that_field()
        {
            var current = new Dictionary<string, string?> { ["Age"] = "29" };

            Plan plan = Build(new[] { new Requested("Gender", "Female") }, current, Known);

            Assert.Null(plan.Error);
            Planned change = Assert.Single(plan.Changes);
            Assert.Equal(("Gender", (string?)null, "Female"), (change.Field, change.OldValue, change.NewValue));
        }

        [Fact]
        public void A_blank_value_clears_the_answer()
        {
            Plan plan = Plan(("Age", "   "));

            Assert.Null(plan.Error);
            Assert.Null(Assert.Single(plan.Changes).NewValue);
        }

        [Fact]
        public void A_field_the_form_does_not_have_cannot_be_invented()
        {
            Plan plan = Plan(("Salary", "100000"));

            Assert.NotNull(plan.Error);
            Assert.Contains("not a field of this form", plan.Error);
            Assert.Empty(plan.Changes);
        }

        [Fact]
        public void The_consent_answer_cannot_be_corrected_because_consent_is_its_own_record()
        {
            foreach (string name in new[] { "Consent", "consent", " CONSENT " })
            {
                Plan plan = Plan((name, "true"));

                Assert.NotNull(plan.Error);
                Assert.Contains("consent", plan.Error, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(plan.Changes);
            }
        }

        [Fact]
        public void Sending_the_value_the_response_already_has_changes_nothing_and_is_reported()
        {
            Plan plan = Plan(("Age", " 29 "));

            Assert.NotNull(plan.Error);
            Assert.Contains("Nothing to change", plan.Error);
            Assert.Equal(new[] { "Age" }, plan.Unchanged);
        }

        [Fact]
        public void An_unchanged_answer_next_to_a_changed_one_is_left_alone_and_the_change_goes_ahead()
        {
            Plan plan = Plan(("Age", "29"), ("Gender", "Female"));

            Assert.Null(plan.Error);
            Assert.Equal(new[] { "Gender" }, plan.Changes.Select(c => c.Field));
            Assert.Equal(new[] { "Age" }, plan.Unchanged);
        }

        [Fact]
        public void The_same_field_twice_in_one_request_is_refused()
        {
            Plan plan = Plan(("Age", "31"), ("age", "32"));

            Assert.NotNull(plan.Error);
            Assert.Contains("more than once", plan.Error);
        }

        [Fact]
        public void An_empty_request_a_blank_field_and_too_many_changes_are_refused()
        {
            Assert.NotNull(Build(null, Current(), Known).Error);
            Assert.NotNull(Build(Array.Empty<Requested>(), Current(), Known).Error);
            Assert.NotNull(Plan((" ", "x")).Error);
            Assert.NotNull(Plan((new string('f', 101), "x")).Error);

            var many = Enumerable.Range(0, MaxChanges + 1).Select(i => new Requested("Age", i.ToString())).ToList();
            Assert.NotNull(Build(many, Current(), Known).Error);
        }

        [Fact]
        public void A_very_long_answer_is_refused()
        {
            Assert.NotNull(Plan(("Comments", new string('x', MaxValueLength + 1))).Error);
            Assert.Null(Plan(("Comments", new string('x', MaxValueLength))).Error);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("  ")]
        [InlineData("typo")]
        public void A_reason_has_to_be_a_few_words(string? reason)
        {
            Assert.NotNull(CheckReason(reason));
        }

        [Fact]
        public void A_proper_reason_is_accepted_but_a_novel_is_not()
        {
            Assert.Null(CheckReason("Age entered wrongly by the agent"));
            Assert.NotNull(CheckReason(new string('x', MaxReasonLength + 1)));
        }

        [Fact]
        public void Both_endpoints_are_privacy_administration_so_closed_to_everyone_but_the_super_admin_until_configured()
        {
            Assert.True(RoleAccessConvention.Table.TryGetValue("Corrections", out var policies));
            Assert.Equal(AccessPolicies.DataProtection, policies.Read);
            Assert.Equal(AccessPolicies.DataProtection, policies.Write);
            Assert.Contains(AccessPolicies.DataProtection, AccessPolicies.ClosedUntilConfigured);
        }

        [Fact]
        public void A_correction_is_deleted_with_its_response_so_erasure_and_the_retention_purge_remove_it()
        {
            // The table follows the answers it corrects: the purge and erasure delete FormResponses rows, and this
            // constraint removes the corrections in the same statement. The live check proves it on a real database.
            string? dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "SIDH_Api", "Scripts", "2026-10-23_ResponseCorrections.sql")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            string script = File.ReadAllText(Path.Combine(dir!, "SIDH_Api", "Scripts", "2026-10-23_ResponseCorrections.sql"));
            Assert.Contains("REFERENCES dbo.FormResponses (ResponseId) ON DELETE CASCADE", script);
        }

        [Fact]
        public void The_service_and_its_dependencies_are_the_ones_the_application_registers()
        {
            Assert.True(typeof(ICorrectionService).IsAssignableFrom(typeof(CorrectionService)));
            Assert.Contains(typeof(CorrectionsController).GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IAuditService));
            Assert.Equal("CorrectFormResponse", CorrectionService.CorrectAction);
        }
    }
}
