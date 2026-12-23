using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.SqlClient;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Refuses to start when a security-critical secret is missing, left at its
    /// placeholder, or too weak to be worth having.
    ///
    /// This exists because the failure it prevents is silent. An application
    /// running on the committed placeholder JWT key looks completely healthy —
    /// it signs tokens, validates them, and serves traffic — while anyone who can
    /// read the repository can mint a token for any user. No amount of session
    /// revocation, rate limiting or header hardening survives that, so it is
    /// checked before the app accepts its first request rather than left to be
    /// noticed.
    ///
    /// Deliberately fatal rather than a warning: a warning in a startup log is
    /// exactly what nobody reads. In Development the checks are relaxed to
    /// warnings so a fresh clone still runs.
    /// </summary>
    public static class SecurityConfigurationGuard
    {
        /// <summary>Minimum signing-key length. HMAC-SHA256 uses a 256-bit key.</summary>
        private const int MinimumKeyBytes = 32;

        /// <summary>
        /// Values shipped in source that must never reach a deployed environment.
        /// Matched case-insensitively on a contains basis, so a key that merely
        /// embeds the placeholder is caught too.
        /// </summary>
        private static readonly string[] KnownPlaceholders =
        {
            "REPLACE_WITH",
            "CHANGE_ME",
            "YOUR_SECRET",
            "SECRET_HERE",
        };

        /// <param name="exposed">
        /// Hashes of secrets known to have been exposed. Defaults to the generated list; tests
        /// pass their own.
        /// </param>
        public static void Validate(
            IConfiguration configuration,
            IHostEnvironment environment,
            ILogger logger,
            IReadOnlyList<ExposedSecrets.Entry>? exposed = null)
        {
            var problems = new List<string>();
            var warnings = new List<string>();

            string? jwtKey = configuration["Jwt:Key"];
            if (string.IsNullOrWhiteSpace(jwtKey))
            {
                problems.Add("Jwt:Key is not configured.");
            }
            else
            {
                if (KnownPlaceholders.Any(p => jwtKey.Contains(p, StringComparison.OrdinalIgnoreCase)))
                {
                    problems.Add(
                        "Jwt:Key is still the placeholder from source control. Anyone who can read the "
                        + "repository can forge a token for any user. Set a real secret in the deployment's "
                        + "configuration (App Service application settings or Key Vault).");
                }

                if (Encoding.UTF8.GetByteCount(jwtKey) < MinimumKeyBytes)
                {
                    problems.Add($"Jwt:Key must be at least {MinimumKeyBytes} bytes for HMAC-SHA256.");
                }
            }

            // The form-link key protects the per-candidate URLs. A missing key is
            // already fatal inside FormLinkProtector; a placeholder is not, and it
            // would let anyone forge a link for any candidate.
            string? linkKey = configuration["App:LinkEncryptionKey"];
            if (!string.IsNullOrWhiteSpace(linkKey)
                && KnownPlaceholders.Any(p => linkKey.Contains(p, StringComparison.OrdinalIgnoreCase)))
            {
                problems.Add("App:LinkEncryptionKey is still a placeholder value.");
            }

            // Two-step verification encrypts TOTP secrets under its own key. If the key is
            // set it must be usable; and enforcing the second factor with no key would
            // leave administrators unable to enrol (and so unable to sign in) — better to
            // refuse to start than to discover that at the login page.
            string? mfaKey = configuration["Mfa:EncryptionKey"];
            if (!string.IsNullOrWhiteSpace(mfaKey))
            {
                if (KnownPlaceholders.Any(p => mfaKey.Contains(p, StringComparison.OrdinalIgnoreCase)))
                {
                    problems.Add("Mfa:EncryptionKey is still a placeholder value.");
                }
                else if (!TryDecodeKey(mfaKey, 32))
                {
                    problems.Add("Mfa:EncryptionKey must be Base64 and decode to exactly 32 bytes.");
                }
            }
            else if (configuration.GetValue<bool>("Mfa:Enforce") && !environment.IsDevelopment())
            {
                problems.Add("Mfa:Enforce is on but Mfa:EncryptionKey is not set, so no one could enrol.");
            }

            // Provider credentials are encrypted under their own key. If one is set it must be usable.
            string? providersKey = configuration["Providers:EncryptionKey"];
            if (!string.IsNullOrWhiteSpace(providersKey))
            {
                if (KnownPlaceholders.Any(p => providersKey.Contains(p, StringComparison.OrdinalIgnoreCase)))
                {
                    problems.Add("Providers:EncryptionKey is still a placeholder value.");
                }
                else if (!TryDecodeKey(providersKey, 32))
                {
                    problems.Add("Providers:EncryptionKey must be Base64 and decode to exactly 32 bytes.");
                }
            }

            // The database connection comes only from the environment now (it carries a
            // password, so it is not kept in the config file). A deployment without it would
            // otherwise start and then fail on the first request.
            if (!environment.IsDevelopment())
            {
                string? connection = configuration.GetConnectionString("DefaultConnection");
                if (string.IsNullOrWhiteSpace(connection))
                {
                    problems.Add(
                        "ConnectionStrings:DefaultConnection is not configured. Set it as an App Service connection "
                        + "string (or the setting ConnectionStrings__DefaultConnection).");
                }
                else if (connection.Contains("(localdb)", StringComparison.OrdinalIgnoreCase))
                {
                    problems.Add("ConnectionStrings:DefaultConnection points at LocalDB, which is a developer database.");
                }
            }

            // Secrets that were committed or shipped in a package must be rotated. Compare the
            // running configuration with their hashes. A hit is a warning so a deployment that
            // has not rotated yet still starts; setting Security:RefuseExposedSecrets=true
            // (do this once everything is rotated) makes it fatal, so an old value can never
            // quietly return.
            bool refuse = configuration.GetValue<bool>("Security:RefuseExposedSecrets");
            foreach (ExposedSecrets.Entry entry in exposed ?? ExposedSecrets.All)
            {
                string? current = CurrentValue(configuration, entry.ConfigKey);
                if (string.IsNullOrEmpty(current) || !HashEquals(current, entry.Sha256Hex))
                {
                    continue;
                }

                string message =
                    $"{entry.ConfigKey.Replace("#Password", " (the password in it)")} is still a value that was committed "
                    + "to source control or shipped in a deployment package. Rotate it (see Docs/Secrets-Rotation-Runbook.md).";
                if (refuse && !environment.IsDevelopment())
                {
                    problems.Add(message);
                }
                else
                {
                    warnings.Add(message);
                }
            }

            // Features that will not work, as distinct from being insecure. Warnings only: a
            // provider's credentials can also come from the CommunicationProvider table.
            if (string.IsNullOrWhiteSpace(configuration["Email:Password"]))
            {
                warnings.Add("Email:Password is not set, so password-reset e-mails cannot be sent.");
            }

            if (string.Equals(configuration["Sms:Provider"], "TataTele", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(configuration["TataSms:ApiKey"]))
                {
                    warnings.Add("Sms:Provider is TataTele but TataSms:ApiKey is not set, so no SMS can be sent.");
                }

                if (string.IsNullOrWhiteSpace(configuration["TataSms:WebhookSecret"]))
                {
                    warnings.Add("Sms:Provider is TataTele but TataSms:WebhookSecret is not set, so SMS delivery callbacks are refused.");
                }
            }

            if (string.Equals(configuration["Sms:Provider"], "TataBulk", StringComparison.OrdinalIgnoreCase))
            {
                foreach (string name in new[] { "ClientId", "Secret", "SenderAddr", "PeId" })
                {
                    if (string.IsNullOrWhiteSpace(configuration[$"TataBulkSms:{name}"]))
                    {
                        warnings.Add($"Sms:Provider is TataBulk but TataBulkSms:{name} is not set, so no SMS can be sent.");
                    }
                }
            }

            if (string.Equals(configuration["WhatsApp:Provider"], "TataTele", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(configuration["TataWhatsApp:ApiKey"]))
                {
                    warnings.Add("WhatsApp:Provider is TataTele but TataWhatsApp:ApiKey is not set, so no WhatsApp can be sent.");
                }

                if (string.IsNullOrWhiteSpace(configuration["TataWhatsApp:WebhookSecret"]))
                {
                    warnings.Add("WhatsApp:Provider is TataTele but TataWhatsApp:WebhookSecret is not set, so WhatsApp status "
                                 + "callbacks and STOP replies are refused.");
                }

                if (string.IsNullOrWhiteSpace(configuration["TataWhatsApp:DefaultTemplateName"]))
                {
                    warnings.Add("WhatsApp:Provider is TataTele but TataWhatsApp:DefaultTemplateName is not set, so a WhatsApp "
                                 + "campaign has no template to send.");
                }
            }

            foreach (string warning in warnings)
            {
                logger.LogWarning("Configuration warning: {Warning}", warning);
            }

            if (problems.Count == 0)
            {
                return;
            }

            string detail = string.Join(Environment.NewLine + "  - ", problems);

            // Development still has to run for someone who has just cloned the repo,
            // so there the same problems are loud but not fatal.
            if (environment.IsDevelopment())
            {
                logger.LogWarning(
                    "Insecure configuration detected (fatal outside Development):{NewLine}  - {Detail}",
                    Environment.NewLine, detail);
                return;
            }

            throw new InvalidOperationException(
                $"Refusing to start with insecure configuration:{Environment.NewLine}  - {detail}");
        }

        /// <summary>The configured value for a key; "Key#Password" means the Password part of a connection string.</summary>
        private static string? CurrentValue(IConfiguration configuration, string configKey)
        {
            const string passwordSuffix = "#Password";
            if (!configKey.EndsWith(passwordSuffix, StringComparison.Ordinal))
            {
                return configuration[configKey];
            }

            string name = configKey[..^passwordSuffix.Length];
            string? connection = name.StartsWith("ConnectionStrings:", StringComparison.Ordinal)
                ? configuration.GetConnectionString(name["ConnectionStrings:".Length..])
                : configuration[name];
            if (string.IsNullOrWhiteSpace(connection))
            {
                return null;
            }

            try
            {
                return new SqlConnectionStringBuilder(connection).Password;
            }
            catch (ArgumentException)
            {
                return null; // not a parsable connection string; nothing to compare
            }
        }

        private static bool HashEquals(string value, string expectedHex)
        {
            byte[] actual = SHA256.HashData(Encoding.UTF8.GetBytes(value));
            byte[] expected;
            try
            {
                expected = Convert.FromHexString(expectedHex);
            }
            catch (FormatException)
            {
                return false;
            }

            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }

        private static bool TryDecodeKey(string base64, int expectedBytes)
        {
            try
            {
                return Convert.FromBase64String(base64).Length == expectedBytes;
            }
            catch (FormatException)
            {
                return false;
            }
        }
    }
}
