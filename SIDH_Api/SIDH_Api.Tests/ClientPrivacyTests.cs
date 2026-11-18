using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    public class ClientPrivacyTests
    {
        [Theory]
        [InlineData("203.0.113.57", "203.0.113.0")]
        [InlineData("10.20.30.40", "10.20.30.0")]
        [InlineData("203.0.113.0", "203.0.113.0")]                      // already truncated: stable
        [InlineData("::ffff:203.0.113.57", "203.0.113.0")]              // IPv4-mapped is treated as IPv4
        [InlineData("2001:db8:abcd:12:3456:789a:bcde:f012", "2001:db8:abcd::")]
        [InlineData("2001:db8:abcd::", "2001:db8:abcd::")]              // already truncated: stable
        [InlineData("::1", "::")]                                        // loopback
        public void An_address_is_cut_to_its_network(string input, string expected)
        {
            Assert.Equal(expected, ClientPrivacy.TruncateIp(input));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("not-an-ip")]
        [InlineData("999.1.1.1")]
        [InlineData("1.2.3.4; DROP TABLE x")]
        public void Anything_that_is_not_an_address_becomes_null(string? input)
        {
            Assert.Null(ClientPrivacy.TruncateIp(input));
        }

        [Fact]
        public void Truncation_is_idempotent_and_never_reveals_the_host_part()
        {
            string once = ClientPrivacy.TruncateIp("198.51.100.200")!;

            Assert.Equal(once, ClientPrivacy.TruncateIp(once));
            Assert.DoesNotContain("200", once.Split('.')[3]);
        }

        [Theory]
        [InlineData("::ffff:203.0.113.57", "203.0.113.57")]
        [InlineData("203.0.113.57", "203.0.113.57")]
        [InlineData("2001:db8::1", "2001:db8::1")]
        public void Normalising_keeps_the_full_address_in_a_canonical_form(string input, string expected)
        {
            Assert.Equal(expected, ClientPrivacy.NormaliseIp(input));
        }

        [Theory]
        [InlineData("Mozilla/5.0 (Linux; Android 13; SM-S918B) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/118.0.0.0 Mobile Safari/537.36", "Chrome/Android/mobile")]
        [InlineData("Mozilla/5.0 (iPhone; CPU iPhone OS 16_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/16.6 Mobile/15E148 Safari/604.1", "Safari/iOS/mobile")]
        [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/118.0.0.0 Safari/537.36 Edg/118.0.2088.46", "Edge/Windows/desktop")]
        [InlineData("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:109.0) Gecko/20100101 Firefox/118.0", "Firefox/Windows/desktop")]
        [InlineData("Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.0 Safari/605.1.15", "Safari/macOS/desktop")]
        [InlineData("Mozilla/5.0 (Linux; Android 12; Redmi Note 9 Build/SKQ1; wv) AppleWebKit/537.36 (KHTML, like Gecko) Version/4.0 Chrome/110.0.0.0 Mobile Safari/537.36", "WebView/Android/mobile")]
        [InlineData("Mozilla/5.0 (iPad; CPU OS 16_6 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) CriOS/118.0.5993.69 Mobile/15E148 Safari/604.1", "Chrome/iOS/tablet")]
        [InlineData("Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)", "Bot")]
        public void A_user_agent_is_reduced_to_browser_os_and_device(string userAgent, string expected)
        {
            Assert.Equal(expected, ClientPrivacy.SummariseUserAgent(userAgent));
        }

        [Fact]
        public void The_summary_carries_no_version_numbers_and_is_short()
        {
            string? summary = ClientPrivacy.SummariseUserAgent(
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/118.0.5993.89 Safari/537.36");

            Assert.NotNull(summary);
            Assert.DoesNotMatch(@"\d", summary);
            Assert.True(summary!.Length <= 40);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        public void Nothing_in_gives_nothing_out(string? input)
        {
            Assert.Null(ClientPrivacy.SummariseUserAgent(input));
        }

        [Fact]
        public void An_unrecognised_agent_still_gets_a_harmless_summary()
        {
            Assert.Equal("Other/Other/desktop", ClientPrivacy.SummariseUserAgent("curl-like-client"));
        }
    }
}
