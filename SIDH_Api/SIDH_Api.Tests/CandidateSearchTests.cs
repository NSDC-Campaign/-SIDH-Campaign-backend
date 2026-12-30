using SIDH_Api.DTOs.Candidates;
using SIDH_Api.Helpers;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    public class CandidateSearchTests
    {
        [Theory]
        [InlineData(null, null)]
        [InlineData(" ", " ")]
        [InlineData("Everyone", null)]
        [InlineData(null, "CA")] // too short to narrow anything
        public void A_status_or_a_reference_id_is_needed(string? status, string? search) =>
            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Status = status, Search = search }));

        [Fact]
        public void Good_filters_are_tidied()
        {
            var q = new CandidateSearchQuery { Status = " skipped ", Reason = "nomobile", Search = " CAN_1 ", StateId = 3, CampaignId = 4 };

            Assert.Null(CandidateStatus.Check(q));
            Assert.Equal(CandidateStatus.Skipped, q.Status);
            Assert.Equal(SkipReason.NoMobile, q.Reason);
            Assert.Equal("CAN_1", q.Search);
            Assert.Equal(4, CandidateStatus.FilterCount(q));
        }

        [Fact]
        public void A_filter_that_cannot_apply_is_refused_not_ignored()
        {
            var day = new DateOnly(2026, 12, 28);

            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Status = CandidateStatus.SmsSent, Reason = SkipReason.NoMobile }));
            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Status = CandidateStatus.Skipped, Reason = "Other" }));
            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Status = CandidateStatus.NotContacted, From = day }));
            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Search = "CAN_1", To = day }));
            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Status = CandidateStatus.SmsSent, From = day, To = day.AddDays(-1) }));
            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Status = CandidateStatus.SmsSent, StateId = 0 }));
            Assert.NotNull(CandidateStatus.Check(new CandidateSearchQuery { Status = CandidateStatus.SmsSent, CampaignId = -1 }));
            Assert.Null(CandidateStatus.Check(new CandidateSearchQuery { Status = CandidateStatus.SmsSent, From = day, To = day }));
        }

        [Fact]
        public void The_page_shows_reference_ids_and_never_who_they_are()
        {
            string[] shown = typeof(CandidateRow).GetProperties().Concat(typeof(CandidateEntry).GetProperties()).Select(p => p.Name).ToArray();

            Assert.Contains("ReferenceId", shown);
            Assert.DoesNotContain(shown, n => new[] { "Mobile", "Phone", "Email", "FullName", "Token", "Link" }.Any(n.Contains));
        }

        [Fact]
        public void The_list_needs_reporting_access_and_the_download_needs_more()
        {
            Assert.Equal((AccessPolicies.Reporting, AccessPolicies.Reporting), RoleAccessConvention.Table["Candidates"]);
            var export = typeof(Controllers.CandidatesController).GetMethod("Export")!;
            Assert.Contains(export.GetCustomAttributes(typeof(Microsoft.AspNetCore.Authorization.AuthorizeAttribute), false),
                a => ((Microsoft.AspNetCore.Authorization.AuthorizeAttribute)a).Policy == AccessPolicies.DataExport);
        }

        [Theory]
        [InlineData("=1+1", "\"'=1+1\"")]
        [InlineData("No \"yet\", sorry", "\"No \"\"yet\"\", sorry\"")]
        [InlineData(null, "\"\"")]
        public void A_csv_value_is_quoted_and_cannot_run_as_a_formula(string? value, string expected) =>
            Assert.Equal(expected, CandidateSearchService.Cell(value));

        [Theory]
        [InlineData(CampaignChannel.Sms, "SMS sent")]
        [InlineData(CampaignChannel.AgentAssisted, "Sent to dialer")]
        public void Contact_is_named_by_its_channel(string channel, string expected) =>
            Assert.Equal(expected, CandidateStatus.ContactLabel(channel));
    }
}
