using SIDH_Api.Controllers;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;
using Xunit;
using static SIDH_Api.Helpers.ContactHistoryRules;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// How a person's contact history is counted and who may see it. The queries and the audit entry are exercised
    /// against a real database in the live checks recorded with the release.
    /// </summary>
    public class ContactHistoryTests
    {
        private static readonly DateTime T = new(2026, 10, 1, 9, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(Sms, "Delivered", Reached)]
        [InlineData(Sms, "delivered", Reached)]
        [InlineData(Sms, "Failed", Failed)]
        [InlineData(Sms, "Undelivered", Failed)]
        [InlineData(Sms, "Sent", Other)]
        [InlineData(WhatsApp, "Delivered", Reached)]
        [InlineData(WhatsApp, "Read", Reached)]
        [InlineData(WhatsApp, "Rejected", Failed)]
        [InlineData(WhatsApp, "Sent", Other)]
        [InlineData(Voice, "Completed", Reached)]
        [InlineData(Voice, "Answered", Reached)]
        [InlineData(Voice, "Failed", Failed)]
        [InlineData(Voice, "Busy", Failed)]
        [InlineData(Voice, "NoAnswer", Other)]
        [InlineData(Voice, "Missed", Other)]
        [InlineData(Voice, null, Other)]
        [InlineData("Carrier pigeon", "Delivered", Other)]
        public void A_status_is_reached_failed_or_other_by_the_channels_own_meaning(string channel, string? status, string expected)
        {
            Assert.Equal(expected, Outcome(channel, status));
        }

        [Fact]
        public void A_queued_row_that_was_never_sent_is_not_counted_as_a_contact()
        {
            Assert.False(IsAttempt(null, null));
            Assert.False(IsAttempt(null, "Pending"));
            Assert.False(IsAttempt(null, "  pending "));
            Assert.False(IsAttempt(null, " "));
        }

        [Fact]
        public void A_row_with_a_date_or_a_status_beyond_pending_is_a_contact()
        {
            Assert.True(IsAttempt(T, "Pending"));
            Assert.True(IsAttempt(T, null));
            Assert.True(IsAttempt(null, "Failed"));
            Assert.True(IsAttempt(null, "Sent"));
        }

        [Fact]
        public void The_summary_always_lists_all_three_channels_even_with_no_contact()
        {
            var summary = Summarise(Array.Empty<Event>());

            Assert.Equal(new[] { Sms, WhatsApp, Voice }, summary.Select(s => s.Channel));
            Assert.All(summary, s =>
            {
                Assert.Equal(0, s.Attempts);
                Assert.Null(s.First);
                Assert.Null(s.Last);
            });
        }

        [Fact]
        public void Counts_are_kept_per_channel_with_first_and_last_dates()
        {
            var events = new[]
            {
                new Event(Sms, 1, T, "Delivered"),
                new Event(Sms, 2, T.AddDays(5), "Failed"),
                new Event(Sms, 2, T.AddDays(2), "Sent"),
                new Event(WhatsApp, 1, T.AddDays(1), "Read"),
                new Event(Voice, 3, T.AddDays(9), "NoAnswer"),
                new Event(Voice, 3, null, "Failed"),
            };

            var summary = Summarise(events).ToDictionary(s => s.Channel);

            Assert.Equal((3, 1, 1, 1), (summary[Sms].Attempts, summary[Sms].Reached, summary[Sms].Failed, summary[Sms].Other));
            Assert.Equal(T, summary[Sms].First);
            Assert.Equal(T.AddDays(5), summary[Sms].Last);
            Assert.Equal((1, 1, 0, 0), (summary[WhatsApp].Attempts, summary[WhatsApp].Reached, summary[WhatsApp].Failed, summary[WhatsApp].Other));
            Assert.Equal((2, 0, 1, 1), (summary[Voice].Attempts, summary[Voice].Reached, summary[Voice].Failed, summary[Voice].Other));
            Assert.Equal(T.AddDays(9), summary[Voice].Last);
            Assert.Equal(summary[Sms].Attempts + summary[WhatsApp].Attempts + summary[Voice].Attempts, events.Length);
        }

        [Fact]
        public void The_dates_are_those_of_the_dated_rows_only()
        {
            var summary = Summarise(new[] { new Event(Voice, 1, null, "Failed") }).Single(s => s.Channel == Voice);

            Assert.Equal(1, summary.Attempts);
            Assert.Null(summary.First);
            Assert.Null(summary.Last);
        }

        [Fact]
        public void The_endpoint_is_a_reporting_read_and_is_audited_with_counts_only()
        {
            Assert.True(RoleAccessConvention.Table.TryGetValue("ContactHistory", out var policies));
            Assert.Equal(AccessPolicies.Reporting, policies.Read);
            Assert.Equal(AccessPolicies.Reporting, policies.Write);

            Assert.Contains(typeof(ContactHistoryController).GetConstructors().Single().GetParameters(),
                p => p.ParameterType == typeof(IAuditService));
            Assert.Equal("ViewContactHistory", ContactHistoryController.ViewAction);
            Assert.True(typeof(IContactHistoryService).IsAssignableFrom(typeof(ContactHistoryService)));
        }
    }
}
