using System.Net;
using Microsoft.AspNetCore.Http;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    public class AuditRequestContextTests
    {
        private const string Chrome =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/118.0.5993.89 Safari/537.36";

        private static HttpContext Request(string? ip, string? userAgent = Chrome)
        {
            var http = new DefaultHttpContext();
            if (ip is not null)
            {
                http.Connection.RemoteIpAddress = IPAddress.Parse(ip);
            }
            if (userAgent is not null)
            {
                http.Request.Headers.UserAgent = userAgent;
            }
            return http;
        }

        [Fact]
        public void A_signed_in_staff_member_gets_the_full_address()
        {
            (string? ip, string? ua) = AuditRequestContext.Capture(Request("203.0.113.57"), userId: 5, action: "CreateCampaign");

            Assert.Equal("203.0.113.57", ip);
            Assert.Equal("Chrome/Windows/desktop", ua);
        }

        [Theory]
        [InlineData("LoginFailed")]
        [InlineData("LoginLocked")]
        [InlineData("MfaFailed")]
        [InlineData("AccountLocked")]
        [InlineData("PasswordResetRequested")]
        [InlineData("TokenRefresh")]
        [InlineData("AccessRefused")]
        public void A_security_event_keeps_the_full_address_even_with_no_known_user(string action)
        {
            // e.g. a failed sign-in for a name that does not exist: the address is the only lead.
            (string? ip, _) = AuditRequestContext.Capture(Request("198.51.100.200"), userId: null, action: action);

            Assert.Equal("198.51.100.200", ip);
        }

        [Fact]
        public void An_anonymous_candidate_action_keeps_only_the_network()
        {
            (string? ip, _) = AuditRequestContext.Capture(Request("198.51.100.200"), userId: null, action: "FormSubmitted");

            Assert.Equal("198.51.100.0", ip);
        }

        [Fact]
        public void An_ipv4_mapped_ipv6_address_is_recorded_as_plain_ipv4()
        {
            (string? ip, _) = AuditRequestContext.Capture(Request("::ffff:203.0.113.57"), userId: 5, action: "Login");

            Assert.Equal("203.0.113.57", ip);
        }

        [Fact]
        public void No_request_means_nothing_is_recorded_and_nothing_fails()
        {
            Assert.Equal((null, null), AuditRequestContext.Capture(null, 5, "Login"));
        }

        [Fact]
        public void A_request_with_no_address_or_agent_records_nulls()
        {
            (string? ip, string? ua) = AuditRequestContext.Capture(Request(null, null), 5, "Login");

            Assert.Null(ip);
            Assert.Null(ua);
        }

        [Fact]
        public void The_raw_user_agent_is_never_stored()
        {
            (_, string? ua) = AuditRequestContext.Capture(Request("203.0.113.57"), 5, "Login");

            Assert.DoesNotContain("118", ua!);
            Assert.DoesNotContain("Mozilla", ua!);
        }

        [Theory]
        [InlineData("Login", true)]
        [InlineData("MfaVerified", true)]
        [InlineData("FormSubmitted", false)]
        [InlineData("ViewCandidateDirectory", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Security_events_are_recognised_by_their_action_name(string? action, bool expected)
        {
            Assert.Equal(expected, AuditRequestContext.IsSecurityEvent(action));
        }
    }
}
