using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SIDH_Api.Controllers;
using SIDH_Api.DTOs.Auth;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Ozonetel;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.WhatsApp;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Automated checks for the application's security controls, so each can be
    /// re-verified on every build instead of by inspection. Each test states the
    /// behaviour a control is relied on for; a failure means a control regressed.
    /// </summary>
    public class RefreshTokenHasherTests
    {
        [Fact]
        public void Hash_is_deterministic_prefixed_and_not_the_input()
        {
            string token = "k3Yp0r1nTokenValue+/==";
            string hash = RefreshTokenHasher.Hash(token);

            Assert.Equal(hash, RefreshTokenHasher.Hash(token));
            Assert.StartsWith(RefreshTokenHasher.Prefix, hash);
            Assert.DoesNotContain(token, hash);
            Assert.NotEqual(hash, RefreshTokenHasher.Hash(token + "x"));
        }

        [Fact]
        public void Known_value_matches_sha256_of_the_utf8_bytes()
        {
            // Same value SQL Server's HASHBYTES('SHA2_256', ...) returns, which is what
            // Scripts/2026-10-15_HashRefreshTokens.sql relies on.
            Assert.Equal(
                "h1:a23ee81c8d37d8d57068587c0b9f0e844e76b65c324ed858b3b771b279be84c8",
                RefreshTokenHasher.Hash("testtoken123"));
        }

        [Fact]
        public void A_value_shaped_like_a_stored_hash_is_recognised_so_it_can_be_refused()
        {
            Assert.True(RefreshTokenHasher.LooksHashed(RefreshTokenHasher.Hash("anything")));
            Assert.False(RefreshTokenHasher.LooksHashed(Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))));
        }
    }

    public class HtmlFormValidatorTests
    {
        private static string Page(string inner) => "<div>" + inner + "</div>";

        [Theory]
        [InlineData("AadhaarNumber")]
        [InlineData("aadhar_no")]
        [InlineData("DateOfBirth")]
        [InlineData("date_of_birth")]
        [InlineData("PANNumber")]
        [InlineData("pan")]
        [InlineData("BankAccountNo")]
        [InlineData("ifscCode")]
        [InlineData("passportNo")]
        public void Restricted_identifier_fields_are_rejected(string fieldName)
        {
            (bool ok, string? error) = HtmlFormValidator.Validate(Page($"<input name=\"{fieldName}\">"));

            Assert.False(ok);
            Assert.Contains("restricted identifier", error);
        }

        [Theory]
        [InlineData("companyName")]
        [InlineData("expandDetails")]
        [InlineData("panelist")]
        [InlineData("cardinalDirection")]
        [InlineData("PreferredCity")]
        [InlineData("WageIncomeBand")]
        public void Look_alike_and_ordinary_fields_are_accepted(string fieldName)
        {
            (bool ok, _) = HtmlFormValidator.Validate(Page($"<input name=\"{fieldName}\">"));
            Assert.True(ok);
        }

        [Fact]
        public void A_css_class_or_visible_text_called_pan_is_not_a_field()
        {
            (bool ok, _) = HtmlFormValidator.Validate(Page("<span class=\"pan\">Pan</span><input name=\"qualification\">"));
            Assert.True(ok);
        }

        [Fact]
        public void The_disallowed_list_can_be_overridden()
        {
            (bool ok, _) = HtmlFormValidator.Validate(Page("<input name=\"pan\">"), new[] { "voter" });
            Assert.True(ok);

            (bool rejected, _) = HtmlFormValidator.Validate(Page("<input name=\"voterId\">"), new[] { "voter" });
            Assert.False(rejected);
        }

        [Theory]
        [InlineData("<script>alert(1)</script>")]
        [InlineData("<a href=\"javascript:alert(1)\">x</a>")]
        [InlineData("<div onclick=\"x()\">x</div>")]
        [InlineData("<img src=\"https://evil.example/x.png\">")]
        [InlineData("<iframe src=\"/x\"></iframe>")]
        public void Active_content_and_external_resources_are_still_rejected(string html)
        {
            (bool ok, _) = HtmlFormValidator.Validate(html);
            Assert.False(ok);
        }
    }

    public class PiiMaskingTests
    {
        [Fact]
        public void Phone_keeps_only_the_last_four_digits()
        {
            string? masked = PiiMasking.MaskPhone("919818818891");

            Assert.NotNull(masked);
            Assert.EndsWith("8891", masked);
            Assert.DoesNotContain("98188", masked);
        }

        [Fact]
        public void Short_or_empty_values_do_not_throw_and_reveal_nothing()
        {
            Assert.DoesNotContain("123", PiiMasking.MaskPhone("12345") ?? "");
            Assert.True(string.IsNullOrEmpty(PiiMasking.MaskPhone(null)));
        }
    }

    public class PasswordTests
    {
        [Fact]
        public void Hash_verifies_only_the_right_password_and_is_salted()
        {
            string a = PasswordHasher.Hash("Correct-Horse-9");
            string b = PasswordHasher.Hash("Correct-Horse-9");

            Assert.NotEqual(a, b);
            Assert.True(PasswordHasher.Verify("Correct-Horse-9", a));
            Assert.False(PasswordHasher.Verify("correct-horse-9", a));
            Assert.False(PasswordHasher.Verify("Correct-Horse-9", "not-a-hash"));
        }

        [Theory]
        [InlineData("Abcdef1!", true)]    // upper, lower, digit, symbol
        [InlineData("abcdefG1", true)]    // lower, upper, digit
        [InlineData("abcdefgh", false)]   // one class
        [InlineData("abcdefg1", false)]   // two classes
        [InlineData("ABCDEFG!", false)]   // two classes
        public void Strong_password_requires_three_character_classes(string password, bool expected)
        {
            Assert.Equal(expected, new StrongPasswordAttribute().IsValid(password));
        }

        [Fact]
        public void An_empty_password_is_left_to_the_required_attribute()
        {
            Assert.True(new StrongPasswordAttribute().IsValid(null));
            Assert.True(new StrongPasswordAttribute().IsValid(string.Empty));
        }
    }

    public class SecurityConfigurationGuardTests
    {
        private static (IConfiguration Config, IHostEnvironment Env) Setup(string environment, string? jwtKey, string? linkKey = null)
        {
            var values = new Dictionary<string, string?>
            {
                ["Jwt:Key"] = jwtKey,
                ["App:LinkEncryptionKey"] = linkKey,
                // Production now requires a real connection string; these tests are about the keys.
                ["ConnectionStrings:DefaultConnection"] = "Server=tcp:db.example.net,1433;Database=x;User ID=u;Password=p-unit-test;Encrypt=True;",
            };
            IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
            IHostEnvironment env = Substitute.For<IHostEnvironment>();
            env.EnvironmentName.Returns(environment);
            return (config, env);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("REPLACE_WITH_A_REAL_SECRET_OF_AT_LEAST_32_CHARS")]
        [InlineData("too-short")]
        public void Production_refuses_to_start_with_a_missing_placeholder_or_weak_signing_key(string? key)
        {
            (IConfiguration config, IHostEnvironment env) = Setup("Production", key);

            Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance));
        }

        [Fact]
        public void Production_starts_with_a_strong_key()
        {
            (IConfiguration config, IHostEnvironment env) = Setup("Production", new string('k', 40));

            SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance); // must not throw
        }

        [Fact]
        public void Production_refuses_a_placeholder_link_encryption_key()
        {
            (IConfiguration config, IHostEnvironment env) = Setup("Production", new string('k', 40), "CHANGE_ME");

            Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance));
        }

        [Fact]
        public void Development_only_warns()
        {
            (IConfiguration config, IHostEnvironment env) = Setup("Development", "too-short");

            SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance); // must not throw
        }
    }

    public class FormLinkProtectorTests
    {
        private static FormLinkProtector Create(byte[]? key = null) =>
            new(Options.Create(new AppSettings
            {
                LinkEncryptionKey = Convert.ToBase64String(key ?? RandomNumberGenerator.GetBytes(32)),
            }));

        [Fact]
        public void A_link_round_trips_and_contains_no_readable_reference()
        {
            FormLinkProtector protector = Create();
            string link = protector.Protect(1024, "SIDH001", CampaignChannel.WhatsApp, isAgent: false);

            Assert.DoesNotContain("SIDH001", link);
            Assert.True(protector.TryUnprotect(link, out int campaignId, out string reference, out string? channel, out bool isAgent));
            Assert.Equal(1024, campaignId);
            Assert.Equal("SIDH001", reference);
            Assert.Equal(CampaignChannel.WhatsApp, channel);
            Assert.False(isAgent);
        }

        [Fact]
        public void A_tampered_link_is_rejected()
        {
            FormLinkProtector protector = Create();
            string link = protector.Protect(7, "REF9", CampaignChannel.Sms);

            char flipped = link[10] == 'A' ? 'B' : 'A';
            string tampered = link[..10] + flipped + link[11..];

            Assert.False(protector.TryUnprotect(tampered, out _, out _, out _, out _));
        }

        [Fact]
        public void A_link_made_with_another_key_is_rejected()
        {
            string link = Create().Protect(7, "REF9", CampaignChannel.Sms);

            Assert.False(Create().TryUnprotect(link, out _, out _, out _, out _));
        }
    }

    public class RateLimiterTests
    {
        [Fact]
        public void Each_signed_in_user_has_their_own_allowance_of_300_a_minute()
        {
            using var limiter = new AuthenticatedUserRateLimiter();

            for (int i = 0; i < 300; i++)
            {
                using var lease = limiter.Acquire("user-1");
                Assert.True(lease.IsAcquired, $"request {i + 1} should be allowed");
            }

            using (var over = limiter.Acquire("user-1"))
            {
                Assert.False(over.IsAcquired, "the 301st request in the window must be refused");
            }

            using var other = limiter.Acquire("user-2");
            Assert.True(other.IsAcquired, "another user must not be affected");
        }
    }

    public class WebhookAuthenticationTests
    {
        private static ControllerContext Context(string body, string? query = null, params (string Name, string Value)[] headers)
        {
            var http = new DefaultHttpContext();
            http.Request.Method = "POST";
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            if (query is not null)
            {
                http.Request.QueryString = new QueryString(query);
            }

            foreach ((string name, string value) in headers)
            {
                http.Request.Headers[name] = value;
            }

            return new ControllerContext { HttpContext = http };
        }

        private static MetaWebhookController Meta(string? appSecret, ControllerContext context) =>
            new(Substitute.For<IWhatsAppService>(),
                Options.Create(new MetaWhatsAppSettings { AppSecret = appSecret }),
                NullLogger<MetaWebhookController>.Instance)
            { ControllerContext = context };

        private static string Sign(string secret, string body) =>
            "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body))).ToLowerInvariant();

        private const string Body = "{\"entry\":[]}";

        [Fact]
        public async Task Meta_rejects_every_call_while_no_app_secret_is_configured()
        {
            var controller = Meta(null, Context(Body, null, ("X-Hub-Signature-256", Sign("anything", Body))));

            var result = await controller.WhatsApp(CancellationToken.None);

            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<StatusCodeResult>(result).StatusCode);
        }

        [Fact]
        public async Task Meta_rejects_a_missing_or_wrong_signature()
        {
            var unsigned = Meta("s3cret", Context(Body));
            var wrong = Meta("s3cret", Context(Body, null, ("X-Hub-Signature-256", Sign("other-secret", Body))));
            var notHex = Meta("s3cret", Context(Body, null, ("X-Hub-Signature-256", "sha256=zzzz")));

            foreach (var controller in new[] { unsigned, wrong, notHex })
            {
                var result = await controller.WhatsApp(CancellationToken.None);
                Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<StatusCodeResult>(result).StatusCode);
            }
        }

        [Fact]
        public async Task Meta_accepts_a_correctly_signed_body_and_rejects_the_same_signature_on_a_changed_body()
        {
            var valid = Meta("s3cret", Context(Body, null, ("X-Hub-Signature-256", Sign("s3cret", Body))));
            Assert.Equal(StatusCodes.Status200OK, Assert.IsAssignableFrom<StatusCodeResult>(await valid.WhatsApp(CancellationToken.None)).StatusCode);

            string changed = "{\"entry\":[{}]}";
            var replay = Meta("s3cret", Context(changed, null, ("X-Hub-Signature-256", Sign("s3cret", Body))));
            Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsAssignableFrom<StatusCodeResult>(await replay.WhatsApp(CancellationToken.None)).StatusCode);
        }

        private static OzonetelWebhookController Ozonetel(string? secret, ControllerContext context) =>
            new(Substitute.For<IOzonetelCampaignService>(),
                Options.Create(new OzonetelSettings { CallbackSecret = secret }),
                NullLogger<OzonetelWebhookController>.Instance)
            { ControllerContext = context };

        [Fact]
        public async Task Ozonetel_rejects_every_call_while_no_callback_secret_is_configured()
        {
            var result = await Ozonetel(null, Context("{}", "?token=anything")).UploadResult(CancellationToken.None);
            Assert.IsType<UnauthorizedResult>(result);
        }

        [Fact]
        public async Task Ozonetel_rejects_a_missing_or_wrong_token_and_accepts_the_right_one()
        {
            Assert.IsType<UnauthorizedResult>(await Ozonetel("abc123", Context("{}")).UploadResult(CancellationToken.None));
            Assert.IsType<UnauthorizedResult>(await Ozonetel("abc123", Context("{}", "?token=wrong")).UploadResult(CancellationToken.None));

            var accepted = await Ozonetel("abc123", Context("{}", "?token=abc123")).UploadResult(CancellationToken.None);
            Assert.IsNotType<UnauthorizedResult>(accepted);
        }
    }

    public class LogRedactionTests
    {
        private static string Redact(string text)
        {
            MethodInfo method = typeof(OzonetelWhatsAppProvider)
                .GetMethod("RedactForLog", BindingFlags.NonPublic | BindingFlags.Static)!;
            return (string)method.Invoke(null, new object?[] { text })!;
        }

        [Fact]
        public void A_request_body_loses_the_number_the_template_text_and_the_form_link_code()
        {
            string body = "{ \"recipient\": { \"id\": \"919818818891\" }, \"kookoo_id\": \"OZNTLWA:918069808457\", "
                          + "\"parameters\": { \"1\": { \"type\": \"text\", \"text\": \"Asha Verma\" } }, "
                          + "\"buttonParameters\": [ { \"parameters\": [ { \"type\": \"text\", \"text\": \"QZCBAACCI53RZUMADHGZEVPN62DNJ\" } ] } ] }";

            string redacted = Redact(body);

            Assert.DoesNotContain("919818818891", redacted);
            Assert.DoesNotContain("98188", redacted);
            Assert.Contains("8891\"", redacted);            // last four digits survive
            Assert.Contains("OZNTLWA:918069808457", redacted); // the business number is not candidate data
            Assert.DoesNotContain("Asha Verma", redacted);
            Assert.DoesNotContain("QZCBAACCI53RZUMADHGZEVPN62DNJ", redacted);
            Assert.Contains("[redacted]", redacted);
        }

        [Fact]
        public void A_response_body_has_numbers_masked()
        {
            string redacted = Redact("{\"id\":\"919995551170\",\"status\":\"accepted\"}");

            Assert.DoesNotContain("9199955", redacted);
            Assert.Contains("1170", redacted);
            Assert.Contains("accepted", redacted);
        }
    }
}
