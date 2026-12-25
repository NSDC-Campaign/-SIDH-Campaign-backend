using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>The short form link sent in SMS: nsdcpmkvy4.in/f/ plus a 12-character random code.</summary>
    public class ShortLinkTests
    {
        private const string ShortBase = "nsdcpmkvy4.in/f/";
        private const string PublicBase = "https://www.nsdcpmkvy4.in";

        [Fact]
        public void A_code_is_12_easy_to_read_characters()
        {
            for (int i = 0; i < 1000; i++)
            {
                string code = ShortLinkCode.New();
                Assert.Equal(12, code.Length);
                Assert.All(code, c => Assert.Contains(c, ShortLinkCode.Alphabet));
                Assert.DoesNotContain(code, c => "ilo01ILO".Contains(c));
                Assert.Equal(code.ToLowerInvariant(), code);
            }
        }

        [Fact]
        public void Codes_do_not_repeat()
        {
            var seen = new HashSet<string>();
            for (int i = 0; i < 100_000; i++)
            {
                Assert.True(seen.Add(ShortLinkCode.New()));
            }
        }

        [Fact]
        public void A_short_code_is_recognised_in_any_letter_case_and_read_in_lower_case()
        {
            string code = ShortLinkCode.New();

            Assert.True(ShortLinkCode.IsShortCode(code));
            Assert.True(ShortLinkCode.IsShortCode(code.ToUpperInvariant()));
            Assert.Equal(code, ShortLinkCode.Normalize(code.ToUpperInvariant()));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("abcdefghjkm")]       // 11
        [InlineData("abcdefghjkmnp")]     // 13
        [InlineData("abcdefghjkm0")]      // a zero
        [InlineData("abcdefghjkm-")]
        [InlineData("6HMZ7OGWCUHJ7ZJUEGPRUFJUCS3LNJM4CRMFBKL7DTQ3QLIM7LPSX2SJH5KZ5IUDFIIXKXN5MH4Q")] // an encrypted dialer link
        public void Other_values_are_not_short_codes_and_are_left_as_they_are(string? value)
        {
            Assert.False(ShortLinkCode.IsShortCode(value));
            if (value is not null)
            {
                Assert.Equal(value, ShortLinkCode.Normalize(value));
            }
        }

        [Fact]
        public void An_older_64_character_token_is_not_a_short_code()
        {
            string token = Convert.ToHexString(new byte[32]);
            Assert.False(ShortLinkCode.IsShortCode(token));
            Assert.Equal(token, ShortLinkCode.Normalize(token));
        }

        [Theory]
        [InlineData("nsdcpmkvy4.in/f/")]
        [InlineData("nsdcpmkvy4.in/f")]
        [InlineData("  nsdcpmkvy4.in/f/  ")]
        public void With_a_short_link_base_the_SMS_link_is_the_base_and_the_code(string shortBase)
        {
            Assert.Equal("nsdcpmkvy4.in/f/k7m2xq9bh4tw", TemplateVariables.FormLinkUrl(PublicBase, shortBase, "k7m2xq9bh4tw"));
        }

        [Fact]
        public void Without_a_short_link_base_the_link_is_the_usual_form_address()
        {
            Assert.Equal($"{PublicBase}/form/k7m2xq9bh4tw", TemplateVariables.FormLinkUrl(PublicBase, null, "k7m2xq9bh4tw"));
            Assert.Equal($"{PublicBase}/form/k7m2xq9bh4tw", TemplateVariables.FormLinkUrl(PublicBase + "/", "", "k7m2xq9bh4tw"));
        }

        [Fact]
        public void An_older_long_token_keeps_its_usual_link_even_with_a_short_link_base()
        {
            string token = Convert.ToHexString(new byte[32]);
            Assert.Equal($"{PublicBase}/form/{token}", TemplateVariables.FormLinkUrl(PublicBase, ShortBase, token));
        }

        [Fact]
        public void Without_a_public_base_url_or_short_base_there_is_no_link()
        {
            Assert.Equal(string.Empty, TemplateVariables.FormLinkUrl(null, null, "k7m2xq9bh4tw"));
            Assert.Equal(ShortBase + "k7m2xq9bh4tw", TemplateVariables.FormLinkUrl(null, ShortBase, "k7m2xq9bh4tw"));
        }

        [Fact]
        public void The_candidate_variables_carry_the_short_link_only_when_asked()
        {
            var candidate = new SidhCandidate { ReferenceId = "REF1" };

            Assert.Equal(ShortBase + "k7m2xq9bh4tw",
                TemplateVariables.ForCandidate(candidate, PublicBase, "k7m2xq9bh4tw", ShortBase)[TemplateVariables.FormLink]);
            Assert.Equal($"{PublicBase}/form/k7m2xq9bh4tw",
                TemplateVariables.ForCandidate(candidate, PublicBase, "k7m2xq9bh4tw")[TemplateVariables.FormLink]);
        }

        private static readonly DateTime SentAt = new(2026, 12, 25, 6, 30, 0);

        [Fact]
        public void The_recipient_list_shows_the_same_link_the_sms_carried()
        {
            string inSms = TemplateVariables.ForCandidate(new SidhCandidate { ReferenceId = "REF1" }, PublicBase, "k7m2xq9bh4tw", ShortBase)[TemplateVariables.FormLink]!;

            Assert.Equal(inSms, TemplateVariables.RecipientFormUrl(PublicBase, ShortBase, "SMS", null, "k7m2xq9bh4tw", SentAt));
            // Without the short address, and with only the short address set.
            Assert.Equal($"{PublicBase}/form/k7m2xq9bh4tw", TemplateVariables.RecipientFormUrl(PublicBase, null, "SMS", null, "k7m2xq9bh4tw", SentAt));
            Assert.Equal(ShortBase + "k7m2xq9bh4tw", TemplateVariables.RecipientFormUrl(null, ShortBase, "SMS", null, "k7m2xq9bh4tw", SentAt));
        }

        [Fact]
        public void The_recipient_list_shows_no_link_nobody_was_given()
        {
            Assert.Null(TemplateVariables.RecipientFormUrl(PublicBase, ShortBase, "SMS", null, "k7m2xq9bh4tw", null)); // not sent yet
            Assert.Null(TemplateVariables.RecipientFormUrl(PublicBase, ShortBase, "IVRS", null, "k7m2xq9bh4tw", SentAt));
            Assert.Null(TemplateVariables.RecipientFormUrl(PublicBase, ShortBase, "AgentAssisted", null, "k7m2xq9bh4tw", SentAt));
            Assert.Null(TemplateVariables.RecipientFormUrl(null, null, "SMS", null, "k7m2xq9bh4tw", SentAt)); // no address set
        }

        [Fact]
        public void The_recipient_list_prefers_the_link_code_the_dialer_or_whatsapp_recorded()
        {
            Assert.Equal(ShortBase + "abcdefgh2345",
                TemplateVariables.RecipientFormUrl(PublicBase, ShortBase, "AgentAssisted", "abcdefgh2345", "k7m2xq9bh4tw", SentAt));
        }

        [Fact]
        public void The_English_message_with_the_short_link_fits_in_one_SMS()
        {
            const string text = "Dear Candidate, Congratulations on completing your training under the Pradhan Mantri Kaushal Vikas Yojana (PMKVY) scheme. Link- ";
            string link = TemplateVariables.FormLinkUrl(PublicBase, ShortBase, ShortLinkCode.New());

            Assert.Equal(128, text.Length);
            Assert.Equal(28, link.Length);
            Assert.Equal(156, text.Length + link.Length); // one SMS holds 160

            // Without the short address (https://www.nsdcpmkvy4.in/form/<code>) it would need two.
            Assert.Equal(171, text.Length + TemplateVariables.FormLinkUrl(PublicBase, null, ShortLinkCode.New()).Length);
        }
    }
}
