using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace SIDH_Api.Helpers
{
    /// <summary>Encrypts and decrypts TOTP secrets for storage.</summary>
    public interface IMfaSecretProtector
    {
        string Protect(byte[] secret);

        /// <summary>Returns false for a value that was not produced by this protector with this key.</summary>
        bool TryUnprotect(string stored, out byte[] secret);
    }

    /// <summary>
    /// AES-256-GCM over the TOTP secret. Stored as "v1." + Base64(nonce | tag | ciphertext).
    ///
    /// A TOTP secret is a shared credential: anyone holding it can generate valid codes
    /// forever. A database backup or an over-broad query must therefore not yield
    /// usable secrets, which is why it is encrypted under a key that lives outside the
    /// database (App Service setting). GCM authenticates as well as encrypts, so a
    /// tampered or wrong-key value fails cleanly instead of decrypting to garbage.
    /// </summary>
    public sealed class MfaSecretProtector : IMfaSecretProtector
    {
        private const string Prefix = "v1.";
        private const int NonceSize = 12;
        private const int TagSize = 16;

        private readonly byte[] _key;

        public MfaSecretProtector(IOptions<MfaSettings> mfa, IOptions<JwtSettings> jwt, IHostEnvironment environment)
        {
            string? configured = mfa.Value.EncryptionKey;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                _key = Convert.FromBase64String(configured);
                if (_key.Length != 32)
                {
                    throw new InvalidOperationException("Mfa:EncryptionKey must decode to exactly 32 bytes.");
                }

                return;
            }

            if (environment.IsDevelopment() && !string.IsNullOrWhiteSpace(jwt.Value.Key))
            {
                // Development convenience only, so a fresh clone can try two-step
                // verification without extra setup. Deliberately not allowed elsewhere:
                // tying the secrets to the JWT key would make rotating that key (which
                // should be easy) silently destroy every enrolment.
                _key = HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(jwt.Value.Key), Encoding.UTF8.GetBytes("sidh-mfa-secret-dev-key-v1"));
                return;
            }

            // Not thrown here: the API must still start for users who do not use two-step
            // verification. It is thrown the first time a secret is actually needed.
            _key = Array.Empty<byte>();
        }

        public string Protect(byte[] secret)
        {
            EnsureKey();
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] tag = new byte[TagSize];
            byte[] ciphertext = new byte[secret.Length];

            using var aes = new AesGcm(_key, TagSize);
            aes.Encrypt(nonce, secret, ciphertext, tag);

            byte[] output = new byte[NonceSize + TagSize + ciphertext.Length];
            nonce.CopyTo(output, 0);
            tag.CopyTo(output, NonceSize);
            ciphertext.CopyTo(output, NonceSize + TagSize);
            return Prefix + Convert.ToBase64String(output);
        }

        public bool TryUnprotect(string stored, out byte[] secret)
        {
            secret = Array.Empty<byte>();
            if (_key.Length != 32 || string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                byte[] data = Convert.FromBase64String(stored[Prefix.Length..]);
                if (data.Length <= NonceSize + TagSize)
                {
                    return false;
                }

                byte[] plaintext = new byte[data.Length - NonceSize - TagSize];
                using var aes = new AesGcm(_key, TagSize);
                aes.Decrypt(
                    data.AsSpan(0, NonceSize),
                    data.AsSpan(NonceSize + TagSize),
                    data.AsSpan(NonceSize, TagSize),
                    plaintext);

                secret = plaintext;
                return true;
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                return false;
            }
        }

        private void EnsureKey()
        {
            if (_key.Length != 32)
            {
                throw new InvalidOperationException(
                    "Mfa:EncryptionKey is not configured. Set it to a Base64-encoded 32-byte key "
                    + "(App Service setting Mfa__EncryptionKey) before enrolling users in two-step verification.");
            }
        }
    }
}
