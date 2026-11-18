using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Secrets are supplied by the environment, never the config file. These tests pin the
    /// startup behaviour that makes a missing or already-exposed secret impossible to miss.
    /// </summary>
    public class SecretsGuardTests
    {
        private const string StrongKey = "0123456789-abcdefghijklmnopqrstuvwxyz-ABCDEFGH";
        private const string Connection = "Server=tcp:db.example.net,1433;Database=x;User ID=u;Password=Sup3r-Secret-pw;Encrypt=True;";

        private static string Sha(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

        private static (IConfiguration Config, IHostEnvironment Env) Setup(
            string environment, string? connection = Connection, string? jwtKey = StrongKey, Dictionary<string, string?>? extra = null)
        {
            var values = new Dictionary<string, string?>
            {
                ["Jwt:Key"] = jwtKey,
                ["ConnectionStrings:DefaultConnection"] = connection,
            };
            foreach (var kv in extra ?? new()) values[kv.Key] = kv.Value;

            IHostEnvironment env = Substitute.For<IHostEnvironment>();
            env.EnvironmentName.Returns(environment);
            return (new ConfigurationBuilder().AddInMemoryCollection(values).Build(), env);
        }

        // ----------------------------------------------------- connection string
        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("   ")]
        public void Production_refuses_to_start_without_a_database_connection(string? connection)
        {
            (IConfiguration config, IHostEnvironment env) = Setup("Production", connection);

            var ex = Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance));
            Assert.Contains("ConnectionStrings:DefaultConnection", ex.Message);
        }

        [Fact]
        public void Production_refuses_to_start_on_a_developer_database()
        {
            (IConfiguration config, IHostEnvironment env) =
                Setup("Production", "Server=(localdb)\\MSSQLLocalDB;Database=SIDH;Trusted_Connection=True;");

            var ex = Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance));
            Assert.Contains("LocalDB", ex.Message);
        }

        [Fact]
        public void Development_may_use_localdb_and_may_have_no_connection_in_the_file()
        {
            (IConfiguration config, IHostEnvironment env) =
                Setup("Development", "Server=(localdb)\\MSSQLLocalDB;Database=SIDH;Trusted_Connection=True;");

            SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance); // must not throw
        }

        [Fact]
        public void The_message_names_every_missing_setting_not_just_the_first()
        {
            (IConfiguration config, IHostEnvironment env) = Setup("Production", connection: null, jwtKey: null);

            var ex = Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance));
            Assert.Contains("Jwt:Key", ex.Message);
            Assert.Contains("ConnectionStrings:DefaultConnection", ex.Message);
        }

        // --------------------------------------------------------- exposed secrets
        [Fact]
        public void A_secret_matching_an_exposed_hash_only_warns_by_default()
        {
            var exposed = new[] { new ExposedSecrets.Entry("Jwt:Key", Sha(StrongKey)) };
            (IConfiguration config, IHostEnvironment env) = Setup("Production");
            var logger = Substitute.For<ILogger>();
            logger.IsEnabled(Arg.Any<LogLevel>()).Returns(true);

            SecurityConfigurationGuard.Validate(config, env, logger, exposed); // must not throw

            logger.ReceivedWithAnyArgs().Log(LogLevel.Warning, default, default(object), default, default!);
        }

        [Fact]
        public void The_same_match_is_fatal_in_production_once_refusal_is_switched_on()
        {
            var exposed = new[] { new ExposedSecrets.Entry("Jwt:Key", Sha(StrongKey)) };
            (IConfiguration config, IHostEnvironment env) =
                Setup("Production", extra: new() { ["Security:RefuseExposedSecrets"] = "true" });

            var ex = Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance, exposed));
            Assert.Contains("Jwt:Key", ex.Message);
            Assert.Contains("rotate", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(StrongKey, ex.Message); // the message must never echo the secret
        }

        [Fact]
        public void A_different_value_is_not_flagged()
        {
            var exposed = new[] { new ExposedSecrets.Entry("Jwt:Key", Sha("some-old-value-that-was-committed-long-ago-0000")) };
            (IConfiguration config, IHostEnvironment env) =
                Setup("Production", extra: new() { ["Security:RefuseExposedSecrets"] = "true" });

            SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance, exposed); // must not throw
        }

        [Fact]
        public void An_exposed_database_password_is_recognised_inside_the_connection_string()
        {
            var exposed = new[] { new ExposedSecrets.Entry("ConnectionStrings:DefaultConnection#Password", Sha("Sup3r-Secret-pw")) };
            (IConfiguration config, IHostEnvironment env) =
                Setup("Production", extra: new() { ["Security:RefuseExposedSecrets"] = "true" });

            var ex = Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance, exposed));
            Assert.Contains("password", ex.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Sup3r-Secret-pw", ex.Message);
        }

        [Fact]
        public void Refusal_never_applies_in_development_so_a_clone_still_runs()
        {
            var exposed = new[] { new ExposedSecrets.Entry("Jwt:Key", Sha(StrongKey)) };
            (IConfiguration config, IHostEnvironment env) =
                Setup("Development", extra: new() { ["Security:RefuseExposedSecrets"] = "true" });

            SecurityConfigurationGuard.Validate(config, env, NullLogger.Instance, exposed); // must not throw
        }

        // ------------------------------------------------------ the generated list
        [Fact]
        public void The_generated_list_holds_only_well_formed_hashes()
        {
            Assert.NotEmpty(ExposedSecrets.All);
            Assert.All(ExposedSecrets.All, e => Assert.Matches("^[0-9a-f]{64}$", e.Sha256Hex));
            Assert.All(ExposedSecrets.All, e => Assert.False(string.IsNullOrWhiteSpace(e.ConfigKey)));
        }

        [Fact]
        public void The_source_config_file_holds_no_exposed_secret()
        {
            // The committed appsettings.json must be free of every value the list knows about.
            string root = AppContext.BaseDirectory;
            string? dir = root;
            while (dir is not null && !File.Exists(Path.Combine(dir, "SIDH_Api", "appsettings.json")))
            {
                dir = Path.GetDirectoryName(dir);
            }
            Assert.NotNull(dir);

            IConfiguration config = new ConfigurationBuilder()
                .AddJsonFile(Path.Combine(dir!, "SIDH_Api", "appsettings.json"), optional: false)
                .Build();

            IHostEnvironment production = Substitute.For<IHostEnvironment>();
            production.EnvironmentName.Returns("Production");

            // Mirror what production does: refuse exposed values. The base file alone has blank
            // secrets, so the only possible problems are the (expected) missing ones.
            var withRefusal = new ConfigurationBuilder()
                .AddConfiguration(config)
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Security:RefuseExposedSecrets"] = "true" })
                .Build();

            var ex = Assert.Throws<InvalidOperationException>(
                () => SecurityConfigurationGuard.Validate(withRefusal, production, NullLogger.Instance));

            Assert.DoesNotContain("committed to source control", ex.Message); // no exposed value present
            Assert.Contains("Jwt:Key is not configured", ex.Message);           // blank, so production would refuse
        }
    }
}
