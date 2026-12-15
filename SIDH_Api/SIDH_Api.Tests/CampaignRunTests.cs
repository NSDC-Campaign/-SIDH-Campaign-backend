using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Background sending: who is still to send after a restart, progress figures, allowed actions, pacing.</summary>
    public class CampaignRunTests
    {
        private static SidhCandidate C(string id) => new() { ReferenceId = id };

        private static readonly HashSet<string> None = new(StringComparer.OrdinalIgnoreCase);

        [Fact]
        public void The_queue_is_in_reference_id_order()
        {
            List<string> queue = CampaignRunService.Queue(new[] { C("B2"), C("a1"), C("C3") }, None);

            Assert.Equal(new[] { "a1", "B2", "C3" }, queue);
        }

        [Fact]
        public void A_resumed_run_sends_to_everyone_not_yet_logged_including_candidates_who_joined_meanwhile()
        {
            // A1, A2 and A4 were sent before a restart. A0 joined the audience during the run (a candidate sync) and sorts
            // before the run's last position; it is still sent to.
            var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a1", "A2", "a4" };

            List<string> queue = CampaignRunService.Queue(new[] { C("A0"), C("A1"), C("A2"), C("A3"), C("A4"), C("A5") }, handled);

            Assert.Equal(new[] { "A0", "A3", "A5" }, queue);
        }

        [Fact]
        public void Anyone_this_run_already_logged_is_never_sent_again()
        {
            // A batch cut short by a restart: A3 was sent (logged) though the batch did not finish.
            var handled = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "a3" };

            List<string> queue = CampaignRunService.Queue(new[] { C("A1"), C("A2"), C("A3"), C("A4") }, handled);

            Assert.Equal(new[] { "A1", "A2", "A4" }, queue);
        }

        [Fact]
        public void Progress_adds_up_sent_failed_and_not_sent()
        {
            var run = new CampaignRun { Status = CampaignRunStatus.Running, Total = 200, Sent = 90, Failed = 6, NotSent = 4, Channel = "SMS", RequestJson = "{}" };

            var r = CampaignRunService.ToResponse(run);

            Assert.Equal(100, r.Done);
            Assert.Equal(100, r.Remaining);
            Assert.Equal(50, r.Percent);
            Assert.True(r.IsActive);
            Assert.True(r.CanPause);
            Assert.False(r.CanResume);
            Assert.True(r.CanStop);
        }

        [Fact]
        public void A_completed_run_shows_100_percent_and_nothing_remaining()
        {
            var run = new CampaignRun { Status = CampaignRunStatus.Completed, Total = 200, Sent = 190, Failed = 5, NotSent = 3, Channel = "SMS", RequestJson = "{}" };

            var r = CampaignRunService.ToResponse(run);

            Assert.Equal(100, r.Percent);
            Assert.Equal(0, r.Remaining);
            Assert.False(r.IsActive);
            Assert.False(r.CanStop);
        }

        [Fact]
        public void The_total_never_shows_less_than_what_is_done()
        {
            var run = new CampaignRun { Status = CampaignRunStatus.Running, Total = 10, Sent = 12, Channel = "SMS", RequestJson = "{}" };

            var r = CampaignRunService.ToResponse(run);

            Assert.Equal(12, r.Total);
            Assert.Equal(0, r.Remaining);
            Assert.Equal(100, r.Percent);
        }

        [Theory]
        [InlineData("Running", true, false, true)]
        [InlineData("Paused", false, true, true)]
        [InlineData("Halted", false, true, true)]
        [InlineData("Completed", false, false, false)]
        [InlineData("Stopped", false, false, false)]
        public void Each_status_allows_its_own_actions(string status, bool pause, bool resume, bool stop)
        {
            Assert.Equal(pause, CampaignRunStatus.CanPause(status));
            Assert.Equal(resume, CampaignRunStatus.CanResume(status));
            Assert.Equal(stop, CampaignRunStatus.CanStop(status));
        }

        [Fact]
        public void The_pacer_spaces_message_starts_to_the_rate()
        {
            var pacer = new SendPacer(10);   // one every 100 ms
            DateTime t = new(2026, 12, 9, 10, 0, 0, DateTimeKind.Utc);

            Assert.Equal(TimeSpan.Zero, pacer.Reserve(t));
            Assert.Equal(TimeSpan.FromMilliseconds(100), pacer.Reserve(t));
            Assert.Equal(TimeSpan.FromMilliseconds(200), pacer.Reserve(t));

            // After a quiet spell no backlog builds up.
            Assert.Equal(TimeSpan.Zero, pacer.Reserve(t.AddSeconds(5)));
        }

        [Fact]
        public void A_pacer_with_no_limit_never_waits()
        {
            var pacer = new SendPacer(0);
            DateTime t = DateTime.UtcNow;

            Assert.Equal(TimeSpan.Zero, pacer.Reserve(t));
            Assert.Equal(TimeSpan.Zero, pacer.Reserve(t));
        }

        [Fact]
        public void Settings_are_kept_within_safe_bounds()
        {
            var s = new CampaignRunSettings { BatchSize = 1, MaxParallelSends = 100, PollSeconds = 0, LeaseSeconds = 5 };

            Assert.Equal(10, s.EffectiveBatchSize);
            Assert.Equal(16, s.EffectiveParallelSends);
            Assert.Equal(TimeSpan.FromSeconds(1), s.PollInterval);
            Assert.Equal(TimeSpan.FromSeconds(120), s.Lease);
        }

        [Fact]
        public void A_state_without_a_language_falls_back_to_english()
        {
            var map = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { ["Haryana"] = "hi", ["Goa"] = null };

            Assert.Equal("hi", StateLanguage.Resolve("haryana", map));
            Assert.Equal("en", StateLanguage.Resolve("Goa", map));
            Assert.Equal("en", StateLanguage.Resolve(null, map));
        }
    }
}
