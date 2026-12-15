using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace SIDH_Api.Helpers
{
    public sealed class CandidateDataSettings
    {
        /// <summary>
        /// Base64 of 32 random bytes. Encrypts candidate names and phone numbers in dbo.NsdcCandidates. Set it as the App
        /// Service setting <c>Candidates__EncryptionKey</c> (a Key Vault reference works), never in appsettings or git, and
        /// keep it different from every other key. Do not change it casually: rows encrypted under the old key cannot be
        /// read under a new one until the next sync writes them again. In Development a key derived from Jwt:Key is used
        /// when this is blank.
        /// </summary>
        public string? EncryptionKey { get; set; }
    }

    public interface ICandidateDataProtector
    {
        /// <summary>True when a key is available.</summary>
        bool IsConfigured { get; }

        /// <summary>Encrypts a value (null stays null). Throws when no key is configured.</summary>
        string? Protect(string? plaintext);

        /// <summary>Decrypts a stored value; null when it is empty or cannot be read (wrong or missing key).</summary>
        string? Reveal(string? stored);

        /// <summary>
        /// A keyed fingerprint (HMAC-SHA256) of a record's values, used only to tell whether a record changed since the
        /// last sync. Keyed, so it cannot be matched against a guessed name or number without the key.
        /// </summary>
        byte[] Fingerprint(IEnumerable<string?> values);
    }

    /// <summary>
    /// AES-256-GCM for candidate names and phone numbers, stored as "enc1." + Base64(nonce | tag | ciphertext), the same
    /// form as the provider credentials. The key lives outside the database (an App Service setting), so a database
    /// backup or an over-broad query does not reveal who the candidates are or how to reach them.
    /// </summary>
    public sealed class CandidateDataProtector : ICandidateDataProtector
    {
        public const string Prefix = "enc1.";
        private const int NonceSize = 12;
        private const int TagSize = 16;
        private const int StackLimit = 512;

        private readonly byte[] _key;
        private readonly byte[] _fingerprintKey;

        /// <summary>
        /// One AES-GCM object per thread, made once and reused: making one for every value (it sets up the key each time)
        /// took about 3 times as long when lakhs of candidates are read. An AesGcm object must not be shared between threads.
        /// </summary>
        private readonly ThreadLocal<AesGcm> _aes;

        public CandidateDataProtector(IOptions<CandidateDataSettings> settings, IOptions<JwtSettings> jwt, IHostEnvironment environment)
        {
            string? configured = settings.Value.EncryptionKey;
            if (!string.IsNullOrWhiteSpace(configured))
            {
                _key = Convert.FromBase64String(configured.Trim());
                if (_key.Length != 32)
                {
                    throw new InvalidOperationException("Candidates:EncryptionKey must decode to exactly 32 bytes.");
                }
            }
            else if (environment.IsDevelopment() && !string.IsNullOrWhiteSpace(jwt.Value.Key))
            {
                // Development convenience only; never allowed elsewhere.
                _key = HMACSHA256.HashData(
                    Encoding.UTF8.GetBytes(jwt.Value.Key), Encoding.UTF8.GetBytes("sidh-candidate-data-dev-key-v1"));
            }
            else
            {
                // The API still starts; the sync refuses to run and the status page says why.
                _key = Array.Empty<byte>();
            }

            // A separate key for fingerprints, so the encryption key itself is never used for two purposes.
            _fingerprintKey = _key.Length == 32
                ? HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes("sidh-candidate-fingerprint-v1"))
                : Array.Empty<byte>();

            byte[] key = _key;
            _aes = new ThreadLocal<AesGcm>(() => new AesGcm(key, TagSize));
        }

        public bool IsConfigured => _key.Length == 32;

        public string? Protect(string? plaintext)
        {
            if (string.IsNullOrEmpty(plaintext))
            {
                return null;
            }

            if (!IsConfigured)
            {
                throw new InvalidOperationException(
                    "Candidates:EncryptionKey is not configured. Set it to a Base64-encoded 32-byte key "
                    + "(App Service setting Candidates__EncryptionKey) before syncing candidates.");
            }

            byte[] data = Encoding.UTF8.GetBytes(plaintext);
            byte[] nonce = RandomNumberGenerator.GetBytes(NonceSize);
            byte[] tag = new byte[TagSize];
            byte[] ciphertext = new byte[data.Length];

            _aes.Value!.Encrypt(nonce, data, ciphertext, tag);

            byte[] output = new byte[NonceSize + TagSize + ciphertext.Length];
            nonce.CopyTo(output, 0);
            tag.CopyTo(output, NonceSize);
            ciphertext.CopyTo(output, NonceSize + TagSize);
            return Prefix + Convert.ToBase64String(output);
        }

        public string? Reveal(string? stored)
        {
            if (string.IsNullOrEmpty(stored) || !stored.StartsWith(Prefix, StringComparison.Ordinal) || !IsConfigured)
            {
                return null;
            }

            // Names and numbers are short, so the bytes are decoded on the stack rather than into new arrays.
            ReadOnlySpan<char> encoded = stored.AsSpan(Prefix.Length);
            int maxLength = encoded.Length / 4 * 3;
            Span<byte> data = maxLength <= StackLimit ? stackalloc byte[StackLimit] : new byte[maxLength];
            Span<byte> plaintext = maxLength <= StackLimit ? stackalloc byte[StackLimit] : new byte[maxLength];
            try
            {
                if (!Convert.TryFromBase64Chars(encoded, data, out int length) || length <= NonceSize + TagSize)
                {
                    return null;
                }

                plaintext = plaintext[..(length - NonceSize - TagSize)];
                _aes.Value!.Decrypt(
                    data[..NonceSize],
                    data[(NonceSize + TagSize)..length],
                    data.Slice(NonceSize, TagSize),
                    plaintext);
                return Encoding.UTF8.GetString(plaintext);
            }
            catch (CryptographicException)
            {
                return null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(plaintext);
            }
        }

        public byte[] Fingerprint(IEnumerable<string?> values)
        {
            if (!IsConfigured)
            {
                throw new InvalidOperationException("Candidates:EncryptionKey is not configured.");
            }

            // Each value is length-prefixed, so ("ab","c") and ("a","bc") differ.
            var sb = new StringBuilder();
            foreach (string? value in values)
            {
                if (value is null)
                {
                    sb.Append("-1:");
                }
                else
                {
                    sb.Append(value.Length).Append(':').Append(value);
                }

                sb.Append('|');
            }

            return HMACSHA256.HashData(_fingerprintKey, Encoding.UTF8.GetBytes(sb.ToString()));
        }
    }
}
