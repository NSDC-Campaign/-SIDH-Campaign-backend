using SIDH_Api.Helpers;
using Xunit;
using static SIDH_Api.Helpers.AnalyticsRules;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// How the analytics dashboard counts, filters and who may see it. The grouped queries themselves are exercised
    /// against a real database (with marked sample data) in the live checks recorded with the release.
    /// </summary>
    public class AnalyticsTests
    {
        [Theory]
        [InlineData("WhatsApp", WhatsApp)]
        [InlineData("whatsapp", WhatsApp)]
        [InlineData("SMS", Sms)]
        [InlineData("IVRS", Ivr)]
        [InlineData("AgentAssisted", AgentCalling)]
        [InlineData("Form", FormLink)]
        [InlineData(null, FormLink)]
        public void A_campaign_channel_maps_to_one_dashboard_channel(string? stored, string expected)
        {
            Assert.Equal(expected, ChannelOf(stored));
        }

        [Fact]
        public void Dashboard_channels_map_back_to_the_stored_campaign_channels()
        {
            Assert.Equal(new[] { CampaignChannel.AgentAssisted, CampaignChannel.Ivrs },
                CampaignChannelsFor(new[] { AgentCalling, Ivr }));
            Assert.Equal(new[] { CampaignChannel.WhatsApp, CampaignChannel.Sms },
                CampaignChannelsFor(new[] { WhatsApp, Sms }));
        }

        [Theory]
        [InlineData(WhatsApp, "Read", Delivered)]
        [InlineData(WhatsApp, "Delivered", Delivered)]
        [InlineData(WhatsApp, "Rejected", Failed)]
        [InlineData(WhatsApp, "Sent", Pending)]
        [InlineData(Sms, "Delivered", Delivered)]
        [InlineData(Sms, "Undelivered", Failed)]
        [InlineData(Sms, "Queued", Pending)]
        [InlineData(AgentCalling, "Completed", Delivered)]
        [InlineData(AgentCalling, "Answered", Delivered)]
        [InlineData(Ivr, "Busy", Failed)]
        [InlineData(Ivr, "NoAnswer", Pending)]
        [InlineData(Ivr, null, Pending)]
        public void A_communication_is_delivered_failed_or_pending_by_its_channels_meaning(string channel, string? status, string expected)
        {
            Assert.Equal(expected, OutcomeOf(channel, status));
        }

        [Theory]
        [InlineData("Completed", Answered)]
        [InlineData("Answered", Answered)]
        [InlineData("Busy", Busy)]
        [InlineData("Failed", CallFailed)]
        [InlineData("Error", CallFailed)]
        [InlineData("NoAnswer", NotAnswered)]
        [InlineData("Missed", NotAnswered)]
        [InlineData("Cancelled", NotAnswered)]
        [InlineData("CallbackRequested", CallbackRequested)]
        [InlineData("Ringing", InProgress)]
        [InlineData(null, InProgress)]
        public void A_call_status_falls_in_one_outcome_group(string? status, string expected)
        {
            Assert.Equal(expected, CallOutcomeOf(status));
        }

        [Fact]
        public void The_response_rate_is_unique_responders_over_unique_targets_and_never_passes_100()
        {
            Assert.Equal(25.0, Rate(25, 100));
            Assert.Equal(33.3, Rate(1, 3));
            Assert.Equal(0, Rate(5, 0));
            Assert.Equal(100, Rate(7, 5));
        }

        [Fact]
        public void Non_responded_is_never_negative()
        {
            Assert.Equal(75, NonResponded(100, 25));
            Assert.Equal(0, NonResponded(3, 5));
        }

        [Fact]
        public void The_change_figure_is_null_when_there_is_nothing_to_compare_with()
        {
            Assert.Equal(50.0, Change(150, 100));
            Assert.Equal(-20.0, Change(80, 100));
            Assert.Null(Change(10, 0));
        }

        [Fact]
        public void The_previous_window_has_the_same_length_and_ends_the_day_before()
        {
            (DateOnly from, DateOnly to) = PreviousWindow(new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 30));
            Assert.Equal(new DateOnly(2026, 9, 1), from);
            Assert.Equal(new DateOnly(2026, 9, 30), to);

            (from, to) = PreviousWindow(new DateOnly(2026, 10, 30), new DateOnly(2026, 10, 30));
            Assert.Equal(new DateOnly(2026, 10, 29), from);
            Assert.Equal(new DateOnly(2026, 10, 29), to);
        }

        [Fact]
        public void An_indian_day_starts_at_half_past_six_the_evening_before_in_utc()
        {
            Assert.Equal(new DateTime(2026, 10, 29, 18, 30, 0), UtcStartOf(new DateOnly(2026, 10, 30)));
        }

        [Fact]
        public void Heatmap_rows_start_on_monday()
        {
            Assert.Equal(0, WeekdayIndex(new DateTime(2026, 10, 26))); // Monday
            Assert.Equal(6, WeekdayIndex(new DateTime(2026, 11, 1)));  // Sunday
        }

        [Fact]
        public void A_filter_reads_states_and_channels_and_drops_duplicates()
        {
            (Filter? filter, string? error) = ParseFilter(
                new DateOnly(2026, 8, 1), new DateOnly(2026, 10, 30), "8, 20,8", "whatsapp,SMS,sms", 12);

            Assert.Null(error);
            Assert.NotNull(filter);
            Assert.Equal(new[] { 8, 20 }, filter!.StateIds);
            Assert.Equal(new[] { WhatsApp, Sms }, filter.Channels);
            Assert.Equal(12, filter.CampaignId);
        }

        [Fact]
        public void Every_channel_ticked_means_no_channel_filter()
        {
            (Filter? filter, _) = ParseFilter(null, null, null, "WhatsApp,SMS,IVR,AgentCalling", null);
            Assert.Empty(filter!.Channels);
        }

        [Theory]
        [InlineData("2026-10-30", "2026-10-01", null, null, null)]
        [InlineData("2020-01-01", "2026-10-30", null, null, null)]
        [InlineData(null, null, "8,abc", null, null)]
        [InlineData(null, null, "0", null, null)]
        [InlineData(null, null, null, "Email", null)]
        [InlineData(null, null, null, null, 0)]
        public void A_bad_filter_is_refused_not_ignored(string? from, string? to, string? states, string? channels, int? campaignId)
        {
            (Filter? filter, string? error) = ParseFilter(
                from is null ? null : DateOnly.Parse(from), to is null ? null : DateOnly.Parse(to), states, channels, campaignId);

            Assert.Null(filter);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }

        [Fact]
        public void Too_many_states_are_refused()
        {
            string states = string.Join(",", Enumerable.Range(1, MaxStates + 1));
            Assert.Null(ParseFilter(null, null, states, null, null).Filter);
        }

        [Fact]
        public void A_persons_history_is_unpacked_campaign_by_campaign()
        {
            // Campaigns 0 and 9 share the first number; campaign 10 opens the second.
            long first = 11L + (8L << 54);
            List<AnalyticsRules.HistoryEntry>? history = AnalyticsRules.UnpackHistory($"{first},15", campaignCount: 12, entries: 3);

            Assert.Equal(
                new[]
                {
                    new AnalyticsRules.HistoryEntry(0, Responded: true, Initiated: true, Reached: false),
                    new AnalyticsRules.HistoryEntry(9, Responded: false, Initiated: false, Reached: false),
                    new AnalyticsRules.HistoryEntry(10, Responded: true, Initiated: true, Reached: true),
                },
                history);
        }

        [Theory]
        [InlineData("20", 2)] // twice in one campaign: 10 + 10
        [InlineData("10", 2)] // more rows than campaigns found
        [InlineData("3", 1)]  // flags without being a recipient
        public void A_history_that_does_not_add_up_is_refused_not_guessed(string packed, int entries) =>
            Assert.Null(AnalyticsRules.UnpackHistory(packed, campaignCount: 3, entries));

        [Fact]
        public void The_dashboard_needs_the_reporting_policy()
        {
            Assert.True(RoleAccessConvention.Table.TryGetValue("Analytics", out var access));
            Assert.Equal(AccessPolicies.Reporting, access.Read);
        }
    }
}
