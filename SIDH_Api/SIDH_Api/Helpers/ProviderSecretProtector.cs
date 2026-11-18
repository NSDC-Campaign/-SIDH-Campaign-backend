using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;

namespace SIDH_Api.Helpers
{
    public sealed class ProviderSecretsSettings
    {
        /// <summary>
        /// Base64 of 32 random bytes. Encrypts the API keys and secrets kept in the
        /// CommunicationProviders table. Set it as the App Service setting
        /// <c>Providers__EncryptionKey</c>; keep it different from every other key. In Development a
        /// key derived from Jwt:Key is used when this is blank.
        /// </summary>
        public string? EncryptionKey { get; set; }
    }

    public interface IProviderSecretProtector
    {
        /// <summary>True when a key is available, so values can be encrypted and decrypted.</summary>
        bool IsConfigured { get; }

        /// <summary>True for a value this protector produced (it carries the "enc1." marker).</summary>
        bool IsProtected(string? value);

        /// <summary>Encrypts a credential. Throws when no key is configured.</summary>
        string Protect(string plaintext);

        /// <summary>
        /// The usable credential for a stored value. A value that is not marked as encrypted is a
        /// legacy plaintext one and is returned unchanged (so existing rows keep working until the
        /// one-off encrypt command is run). Returns null when an encrypted value cannot be read
        /// (wrong or missing key).
        /// </summary>
        string? Reveal(string? stored);
    }

    /// <summary>
    /// AES-256-GCM for credentials stored in the database, as "enc1." + Base64(nonce | tag | ciphertext).
    ///
    /// The CommunicationProviders table holds the API keys that let this application send SMS, WhatsApp
    /// messages and place calls. In clear, a database backup or an over-broad query hands those keys
    /// to whoever reads it. Encrypted under a key that lives outside the database (an App Service
    /// setting), the database alone is no longer enough. GCM also authenticates, so a tampered value
    /// is refused rather than decrypting to something wrong.
    /// </summary>
    public sealed class ProviderSecretProtector : IProviderSecretProtector
    {
        public const string Prefix = "enc1.";
        private const int NonceSize = 12;
        private const int TagSize = 16;

        private readonly byte[] _key;

        public ProviderSecretProtector(IOptions<ProviderSecretsSettings> settings, IOptions<JwtSettings> jwt, IHostEnvironment environment)
        {
            string? configured = settings.Value.EncryptionKey;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                _key = Convert.FromBase64String(configured);
                if (_key.Length != 32)
                {
                    throw new InvalidOperationException("Providers:EncryptionKey must decode to exactly 32 bytes.");
                }

                return;
            }

            if (environment.IsDevelopment() && !string.IsNullOrWhiteSpace(jwt.Value.Key))
            {
                // Development convenience only. Deliberately not allowed elsewhere: tying stored
                // credentials to the JWT key would make rotating that key destroy them.
                _key = HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(jwt.Value.Key), Encoding.UTF8.GetBytes("sidh-provider-secret-dev-key-v1"));
                return;
            }

            // The API must still start with no key: existing plaintext rows keep working. A key is
            // demanded the moment something is actually encrypted.
            _key = Array.Empty<byte>();
        }

        public bool IsConfigured => _key.Length == 32;

        public bool IsProtected(string? value) =>
            !string.IsNullOrEmpty(value) && value.StartsWith(Prefix, StringComparison.Ordinal);

        public string Protect(string plaintext)
        {
            if (!IsConfigured)
            {
                throw new InvalidOperationException(
                    "Providers:EncryptionKey is not configured. Set it to a Base64-encoded 32-byte key "
                    + "(App Service setting Providers__EncryptionKey) before encrypting provider credentials.");
            }

            byte[] data = Encoding.UTF8.GetBytes(plaintext);
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] tag = new byte[TagSize];
            byte[] ciphertext = new byte[data.Length];

            using var aes = new AesGcm(_key, TagSize);
            aes.Encrypt(nonce, data, ciphertext, tag);

            byte[] output = new byte[NonceSize + TagSize + ciphertext.Length];
            nonce.CopyTo(output, 0);
            tag.CopyTo(output, NonceSize);
            ciphertext.CopyTo(output, NonceSize + TagSize);
            return Prefix + Convert.ToBase64String(output);
        }

        public string? Reveal(string? stored)
        {
            if (string.IsNullOrEmpty(stored) || !IsProtected(stored))
            {
                return stored; // empty, or a legacy plaintext value
            }

            if (!IsConfigured)
            {
                return null;
            }

            try
            {
                byte[] data = Convert.FromBase64String(stored[Prefix.Length..]);
                if (data.Length <= NonceSize + TagSize)
                {
                    return null;
                }

                byte[] plaintext = new byte[data.Length - NonceSize - TagSize];
                using var aes = new AesGcm(_key, TagSize);
                aes.Decrypt(
                    data.AsSpan(0, NonceSize),
                    data.AsSpan(NonceSize + TagSize),
                    data.AsSpan(NonceSize, TagSize),
                    plaintext);

                return Encoding.UTF8.GetString(plaintext);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                return null;
            }
        }
    }

    public static class ProviderSecretExtensions
    {
        private static readonly HashSet<int> WarnedPlaintext = new();
        private static readonly HashSet<int> WarnedUnreadable = new();

        /// <summary>
        /// Replaces a freshly loaded (detached) provider row's credentials with their usable values,
        /// so every provider implementation keeps reading <c>ApiKey</c> and <c>ApiSecret</c> as before.
        /// Once per process per row, logs if a credential is still stored in clear or cannot be read.
        /// </summary>
        public static CommunicationProvider? WithRevealedSecrets(
            this CommunicationProvider? provider, IProviderSecretProtector protector, ILogger logger)
        {
            if (provider is null)
            {
                return null;
            }

            bool plaintext = false, unreadable = false;
            foreach (string? stored in new[] { provider.ApiKey, provider.ApiSecret })
            {
                if (string.IsNullOrEmpty(stored)) continue;
                if (!protector.IsProtected(stored)) plaintext = true;
                else if (protector.Reveal(stored) is null) unreadable = true;
            }

            provider.ApiKey = protector.Reveal(provider.ApiKey);
            provider.ApiSecret = protector.Reveal(provider.ApiSecret);

            if (plaintext && WarnedPlaintext.Add(provider.ProviderId))
            {
                logger.LogWarning(
                    "Provider '{Provider}' (id {Id}) stores a credential in plain text. Run: dotnet SIDH_Api.dll --encrypt-provider-secrets",
                    provider.ProviderName, provider.ProviderId);
            }

            if (unreadable && WarnedUnreadable.Add(provider.ProviderId))
            {
                logger.LogError(
                    "Provider '{Provider}' (id {Id}) has an encrypted credential that cannot be read. "
                    + "Check Providers:EncryptionKey: it may be missing or may have changed since the value was encrypted.",
                    provider.ProviderName, provider.ProviderId);
            }

            return provider;
        }
    }
}
