using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    public class LogRedactionPathTests
    {
        private const string Base32Code = "QZCBAACCI53RZUMADHGZEVPN62DNJCOY6QOHR527L5BEXRWP54YI334LOOLAN4ZT2P6A";
        private const string HexToken = "318C3CD12C0F708927B2727079D59C6563B2DB0490EA89C2C800FDE096BE3CB1";
        private const string LegacyCode = "FKRAAkXQJ2curQkqjyHHpvibmLXKLPImjM-_abc";

        [Theory]
        [InlineData("/api/forms/token/" + Base32Code)]
        [InlineData("/api/forms/token/" + HexToken)]
        [InlineData("/api/forms/token/" + LegacyCode)]
        [InlineData("/api/track/form-submitted/" + HexToken)]
        public void A_link_code_in_a_known_route_never_reaches_the_log(string path)
        {
            string logged = LogRedaction.Path(path);

            Assert.DoesNotContain(Base32Code, logged);
            Assert.DoesNotContain(HexToken, logged);
            Assert.DoesNotContain(LegacyCode, logged);
            Assert.EndsWith(LogRedaction.Placeholder, logged);
        }

        [Fact]
        public void The_route_itself_stays_readable_so_the_log_is_still_useful()
        {
            Assert.Equal("/api/forms/token/" + LogRedaction.Placeholder, LogRedaction.Path("/api/forms/token/" + HexToken));
            Assert.Equal("/api/track/form-submitted/" + LogRedaction.Placeholder, LogRedaction.Path("/api/track/form-submitted/" + HexToken));
        }

        [Fact]
        public void A_credential_in_a_route_nobody_listed_is_still_caught()
        {
            // The safety net: a future route that puts a long code in the path.
            string logged = LogRedaction.Path("/api/something/new/" + HexToken + "/details");

            Assert.DoesNotContain(HexToken, logged);
            Assert.Equal("/api/something/new/" + LogRedaction.Placeholder + "/details", logged);
        }

        [Theory]
        [InlineData("/api/campaigns/1024/audience-preview")]
        [InlineData("/api/campaigns/1024/execute")]
        [InlineData("/api/auth/refresh-token")]
        [InlineData("/api/auth/mfa/challenge/setup/confirm")]
        [InlineData("/api/webhooks/smartflo/call-events")]
        [InlineData("/api/sidh/candidates")]
        [InlineData("/api/forms/preview/student-feedback-and-registration-form-final.html")]
        [InlineData("/forms/skill-training-registration.html")]
        [InlineData("/")]
        [InlineData("")]
        public void Ordinary_paths_pass_through_unchanged(string path)
        {
            Assert.Equal(path, LogRedaction.Path(path));
        }

        [Fact]
        public void Null_is_handled()
        {
            Assert.Equal(string.Empty, LogRedaction.Path((string?)null));
        }

        [Fact]
        public void A_path_string_with_a_query_part_is_redacted_up_to_it()
        {
            string logged = LogRedaction.Path("/api/forms/token/" + HexToken + "?x=1");

            Assert.DoesNotContain(HexToken, logged);
        }
    }
}
