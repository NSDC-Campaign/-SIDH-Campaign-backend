using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    public class DeviceGroupTests
    {
        // JioPhone (KaiOS) says "Android" too; it must still count as a keypad phone.
        private const string JioPhone =
            "Mozilla/5.0 (Mobile; LYF/F300B/LYF-F300B-001-01-15-130718-i; Android; rv:48.0) Gecko/48.0 Firefox/48.0 KAIOS/2.5";
        private const string OperaMiniJ2me = "Opera/9.80 (J2ME/MIDP; Opera Mini/4.2.13337/191.229; U; en) Presto/2.12.423 Version/12.16";
        private const string Nokia = "Nokia2720/2.0 (KAIOS) Series30Plus";
        private const string AndroidChrome =
            "Mozilla/5.0 (Linux; Android 13; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/118.0.0.0 Mobile Safari/537.36";
        private const string IPhone =
            "Mozilla/5.0 (iPhone; CPU iPhone OS 16_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/16.6 Mobile/15E148 Safari/604.1";
        private const string WindowsEdge =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/118.0.0.0 Safari/537.36 Edg/118.0.2088.46";

        [Theory]
        [InlineData(JioPhone, "Firefox/KaiOS/keypad")]
        [InlineData(OperaMiniJ2me, "Opera/Feature/keypad")]
        public void Keypad_phone_browsers_are_summarised_as_keypad(string userAgent, string expected)
        {
            Assert.Equal(expected, ClientPrivacy.SummariseUserAgent(userAgent));
        }

        [Theory]
        [InlineData(JioPhone, DeviceGroup.KeypadPhone)]
        [InlineData(OperaMiniJ2me, DeviceGroup.KeypadPhone)]
        [InlineData(Nokia, DeviceGroup.KeypadPhone)]
        [InlineData(AndroidChrome, DeviceGroup.Android)]
        [InlineData(IPhone, DeviceGroup.Apple)]
        [InlineData(WindowsEdge, DeviceGroup.Computer)]
        [InlineData("curl-like-client", DeviceGroup.Unknown)]
        public void A_browser_is_placed_in_its_group(string userAgent, string expected)
        {
            Assert.Equal(expected, DeviceGroup.FromSummary(ClientPrivacy.SummariseUserAgent(userAgent)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Bot")]
        [InlineData("garbage")]
        public void Missing_or_odd_summaries_are_unknown(string? summary)
        {
            Assert.Equal(DeviceGroup.Unknown, DeviceGroup.FromSummary(summary));
        }

        [Fact]
        public void An_unplaced_browser_with_a_tiny_screen_and_no_touch_is_a_keypad_phone()
        {
            Assert.Equal(DeviceGroup.KeypadPhone, DeviceGroup.Classify("Other/Other/desktop", 240, 320, false));
            Assert.Equal(DeviceGroup.KeypadPhone, DeviceGroup.Classify("Other/Other/desktop", 240, 320, null));
        }

        [Fact]
        public void A_tiny_touch_screen_or_a_normal_screen_stays_unknown()
        {
            Assert.Equal(DeviceGroup.Unknown, DeviceGroup.Classify("Other/Other/desktop", 240, 320, true));
            Assert.Equal(DeviceGroup.Unknown, DeviceGroup.Classify("Other/Other/desktop", 360, 800, false));
            Assert.Equal(DeviceGroup.Unknown, DeviceGroup.Classify("Other/Other/desktop", null, null, null));
        }

        [Fact]
        public void The_screen_never_overrides_a_known_browser()
        {
            // A smartphone zoomed right out can report a small screen; the browser text wins.
            Assert.Equal(DeviceGroup.Android, DeviceGroup.Classify("Chrome/Android/mobile", 240, 320, false));
        }

        [Theory]
        [InlineData("Agent", "Chrome/Windows/desktop", DeviceGroup.Agent)]
        [InlineData("OzonetelAgent", "Chrome/Windows/desktop", DeviceGroup.Agent)]
        [InlineData("Candidate", "Firefox/KaiOS/keypad", DeviceGroup.KeypadPhone)]
        [InlineData(null, "Chrome/Android/mobile", DeviceGroup.Android)]
        [InlineData(null, null, DeviceGroup.Unknown)]
        public void A_submission_shows_agent_or_the_candidate_device(string? submittedBy, string? summary, string expected)
        {
            Assert.Equal(expected, DeviceGroup.OfSubmission(submittedBy, summary));
        }

        [Fact]
        public void Tally_adds_up_per_group_in_display_order()
        {
            var rows = new (string?, long)[]
            {
                ("Chrome/Windows/desktop", 2),
                ("Chrome/Android/mobile", 5),
                ("Samsung/Android/mobile", 3),
                (null, 1),
                ("Firefox/KaiOS/keypad", 4),
            };

            var result = DeviceGroup.Tally(rows);

            Assert.Equal(
                new[] { (DeviceGroup.Android, 8L), (DeviceGroup.KeypadPhone, 4L), (DeviceGroup.Computer, 2L), (DeviceGroup.Unknown, 1L) },
                result.ToArray());
        }

        [Fact]
        public void Order_folds_unexpected_group_names_into_unknown()
        {
            var result = DeviceGroup.Order(new[] { ("Computer", 1L), ("Something new", 2L), ("Unknown", 3L), ("Android", 4L) });

            Assert.Equal(new[] { (DeviceGroup.Android, 4L), (DeviceGroup.Computer, 1L), (DeviceGroup.Unknown, 5L) }, result.ToArray());
        }
    }
}
