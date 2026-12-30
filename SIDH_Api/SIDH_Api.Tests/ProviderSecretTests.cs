using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    public class ProviderSecretProtectorTests
    {
        private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        private static ProviderSecretProtector Create(string? key, string environment = "Production")
        {
            IHostEnvironment env = Substitute.For<IHostEnvironment>();
            env.EnvironmentName.Returns(environment);
            return new ProviderSecretProtector(
                Options.Create(new ProviderSecretsSettings { EncryptionKey = key }),
                Options.Create(new JwtSettings { Key = "unit-test-signing-key-0123456789abcdef" }),
                env);
        }

        [Fact]
        public void A_credential_round_trips_and_is_not_readable_in_storage()
        {
            ProviderSecretProtector protector = Create(NewKey());
            const string credential = "KKtest0000000000000000000000000000ab";

            string stored = protector.Protect(credential);

            Assert.StartsWith("enc1.", stored);
            Assert.DoesNotContain(credential, stored);
            Assert.True(protector.IsProtected(stored));
            Assert.Equal(credential, protector.Reveal(stored));
        }

        [Fact]
        public void The_same_credential_encrypts_differently_each_time()
        {
            ProviderSecretProtector protector = Create(NewKey());

            Assert.NotEqual(protector.Protect("same-value"), protector.Protect("same-value"));
        }

        [Fact]
        public void A_long_credential_with_symbols_survives()
        {
            ProviderSecretProtector protector = Create(NewKey());
            string credential = new string('x', 300) + "$&%+/=\"' ünïcode";

            Assert.Equal(credential, protector.Reveal(protector.Protect(credential)));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("a-legacy-plaintext-key")]
        public void Empty_and_legacy_plaintext_values_are_returned_unchanged_so_existing_rows_keep_working(string? stored)
        {
            ProviderSecretProtector protector = Create(NewKey());

            Assert.Equal(stored, protector.Reveal(stored));
            Assert.False(protector.IsProtected(stored));
        }

        [Fact]
        public void Legacy_plaintext_still_works_when_no_key_is_configured()
        {
            ProviderSecretProtector protector = Create(null);

            Assert.False(protector.IsConfigured);
            Assert.Equal("a-legacy-plaintext-key", protector.Reveal("a-legacy-plaintext-key"));
        }

        [Fact]
        public void A_tampered_value_or_a_different_key_is_refused_as_null_not_garbage()
        {
            ProviderSecretProtector protector = Create(NewKey());
            string stored = protector.Protect("secret-value");
            // Change a character in the middle of the Base64 body. (The last data character before the padding
            // carries unused bits, so changing it can leave the decoded bytes identical: an occasional false pass.)
            int at = stored.Length / 2;
            char flipped = stored[at] == 'A' ? 'B' : 'A';
            string tampered = stored[..at] + flipped + stored[(at + 1)..];

            Assert.Null(protector.Reveal(tampered));
            Assert.Null(Create(NewKey()).Reveal(stored));
            Assert.Null(protector.Reveal("enc1.not-base64!"));
            Assert.Null(protector.Reveal("enc1.AAAA"));
        }

        [Fact]
        public void Without_a_key_an_encrypted_value_cannot_be_read_and_nothing_can_be_encrypted()
        {
            string stored = Create(NewKey()).Protect("secret-value");
            ProviderSecretProtector noKey = Create(null);

            Assert.Null(noKey.Reveal(stored));
            Assert.Throws<InvalidOperationException>(() => noKey.Protect("anything"));
        }

        [Fact]
        public void Development_without_a_key_derives_one()
        {
            ProviderSecretProtector protector = Create(null, "Development");

            Assert.True(protector.IsConfigured);
            Assert.Equal("v", protector.Reveal(protector.Protect("v")));
        }

        [Fact]
        public void A_key_of_the_wrong_length_is_rejected_at_start()
        {
            Assert.Throws<InvalidOperationException>(() => Create(Convert.ToBase64String(new byte[16])));
        }
    }

    public class ProviderSecretExtensionsTests
    {
        private static ProviderSecretProtector Protector() =>
            new(Options.Create(new ProviderSecretsSettings { EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }),
                Options.Create(new JwtSettings { Key = "unit-test-signing-key-0123456789abcdef" }),
                Substitute.For<IHostEnvironment>());

        [Fact]
        public void A_loaded_row_comes_back_with_usable_credentials()
        {
            ProviderSecretProtector protector = Protector();
            var row = new CommunicationProvider
            {
                ProviderId = 1, ProviderName = "TataTele",
                ApiKey = protector.Protect("the-api-key"), ApiSecret = protector.Protect("the-api-secret"),
            };

            CommunicationProvider? revealed = row.WithRevealedSecrets(protector, NullLogger.Instance);

            Assert.Equal("the-api-key", revealed!.ApiKey);
            Assert.Equal("the-api-secret", revealed.ApiSecret);
        }

        [Fact]
        public void A_row_still_in_plaintext_is_passed_through_so_nothing_breaks_before_the_migration()
        {
            var row = new CommunicationProvider { ProviderId = 2, ProviderName = "Twilio", ApiKey = "legacy-key", ApiSecret = null };

            CommunicationProvider? revealed = row.WithRevealedSecrets(Protector(), NullLogger.Instance);

            Assert.Equal("legacy-key", revealed!.ApiKey);
            Assert.Null(revealed.ApiSecret);
        }

        [Fact]
        public void A_row_with_one_of_each_works()
        {
            ProviderSecretProtector protector = Protector();
            var row = new CommunicationProvider { ProviderId = 3, ApiKey = protector.Protect("enc"), ApiSecret = "plain" };

            CommunicationProvider? revealed = row.WithRevealedSecrets(protector, NullLogger.Instance);

            Assert.Equal("enc", revealed!.ApiKey);
            Assert.Equal("plain", revealed.ApiSecret);
        }

        [Fact]
        public void An_unreadable_value_becomes_null_never_the_ciphertext()
        {
            string foreign = Protector().Protect("secret-from-another-key");
            var row = new CommunicationProvider { ProviderId = 4, ApiKey = foreign };

            CommunicationProvider? revealed = row.WithRevealedSecrets(Protector(), NullLogger.Instance);

            Assert.Null(revealed!.ApiKey);
        }

        [Fact]
        public void No_row_means_no_row()
        {
            CommunicationProvider? none = null;

            Assert.Null(none.WithRevealedSecrets(Protector(), NullLogger.Instance));
        }
    }

    public class ProviderKeyGuardTests
    {
        private static (IConfiguration, IHostEnvironment) Setup(string? providersKey)
        {
            var values = new Dictionary<string, string?>
            {
                ["Jwt:Key"] = new string('k', 40),
                ["ConnectionStrings:DefaultConnection"] = "Server=tcp:db.example.net,1433;Database=x;User ID=u;Password=p-unit;Encrypt=True;",
                ["Providers:EncryptionKey"] = providersKey,
            };
            IHostEnvironment env = Substitute.For<IHostEnvironment>();
            env.EnvironmentName.Returns("Production");
            return (new ConfigurationBuilder().AddInMemoryCollection(values).Build(), env);
        }

        [Fact]
        public void Production_refuses_a_provider_key_that_is_not_a_32_byte_base64_value()
        {
            (IConfiguration config, IHostEnvironment env) = Setup("not-base64-and-too-short");

            var ex = Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance));
            Assert.Contains("Providers:EncryptionKey", ex.Message);
        }

        [Fact]
        public void A_valid_key_or_no_key_is_accepted()
        {
            (IConfiguration withKey, IHostEnvironment env) = Setup(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
            SecurityConfigurationGuard.Validate(withKey, env, NullLogger.Instance);

            (IConfiguration withoutKey, _) = Setup(null);
            SecurityConfigurationGuard.Validate(withoutKey, env, NullLogger.Instance); // existing plaintext rows must keep working
        }
    }
}
