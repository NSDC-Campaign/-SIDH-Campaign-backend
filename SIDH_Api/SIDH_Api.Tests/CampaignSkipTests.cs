using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    public class CampaignSkipTests
    {
        [Fact]
        public void Every_skip_reason_has_a_plain_label()
        {
            foreach (string reason in SkipReason.All)
            {
                Assert.NotEqual(reason, SkipReason.Label(reason));
                Assert.True(SkipReason.IsKnown(reason));
            }

            Assert.False(SkipReason.IsKnown("AlreadySent"));
            Assert.False(SkipReason.IsKnown(null));
        }

        [Fact]
        public void A_refused_sms_is_put_under_the_right_reason()
        {
            var noNumber = new SidhCandidate { ReferenceId = "R1", MobileNumber = " " };
            var withNumber = new SidhCandidate { ReferenceId = "R2", MobileNumber = "9000000000" };

            Assert.Equal(SkipReason.NoMobile, SmsCampaignSender.NotSentReason(noNumber, "anything"));
            Assert.Equal(SkipReason.WrongNumber, SmsCampaignSender.NotSentReason(withNumber, NumberFlagMessages.Blocked));
            Assert.Equal(SkipReason.OptedOut,
                SmsCampaignSender.NotSentReason(withNumber, "This person has asked not to be contacted by SMS."));
            Assert.Equal(SkipReason.NotSent, SmsCampaignSender.NotSentReason(withNumber, "Campaign is paused."));
            Assert.Equal(SkipReason.NotSent, SmsCampaignSender.NotSentReason(withNumber, null));
        }
    }
}
