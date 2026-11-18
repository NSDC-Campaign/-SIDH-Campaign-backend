using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Time-based one-time passwords, RFC 6238 (on top of RFC 4226 HOTP): HMAC-SHA1,
    /// 30-second steps, 6 digits. Those are the parameters every authenticator app
    /// (Google Authenticator, Microsoft Authenticator, Authy …) assumes, so they are
    /// fixed here rather than configurable.
    ///
    /// Implemented directly rather than through a package: the algorithm is a dozen
    /// lines, it is specified by RFC with published test vectors (see the unit tests),
    /// and one less dependency is one less thing to track advisories for.
    /// </summary>
    public static class Totp
    {
        public const int Digits = 6;
        public const int PeriodSeconds = 30;
        public const int SecretBytes = 20; // 160 bits, the RFC 4226 recommendation

        /// <summary>A new random secret.</summary>
        public static byte[] GenerateSecret() => RandomNumberGenerator.GetBytes(SecretBytes);

        /// <summary>The secret as an authenticator app expects it: Base32, upper-case, no padding.</summary>
        public static string ToBase32(byte[] secret) => Base32Url.Encode(secret);

        public static bool TryFromBase32(string value, out byte[] secret) =>
            Base32Url.TryDecode(value.Trim().ToUpperInvariant(), out secret);

        /// <summary>The 30-second time step a moment falls in.</summary>
        public static long StepFor(DateTimeOffset moment) => moment.ToUnixTimeSeconds() / PeriodSeconds;

        /// <summary>The code for a given step (RFC 4226 dynamic truncation).</summary>
        public static string Compute(byte[] secret, long step, int digits = Digits)
        {
            Span<byte> counter = stackalloc byte[8];
            BinaryPrimitives.WriteInt64BigEndian(counter, step);

            byte[] hash = HMACSHA1.HashData(secret, counter);
            int offset = hash[^1] & 0x0F;
            int binary = ((hash[offset] & 0x7F) << 24)
                         | (hash[offset + 1] << 16)
                         | (hash[offset + 2] << 8)
                         | hash[offset + 3];

            int modulus = 1;
            for (int i = 0; i < digits; i++)
            {
                modulus *= 10;
            }

            return (binary % modulus).ToString().PadLeft(digits, '0');
        }

        /// <summary>
        /// Checks a code against the steps around <paramref name="now"/>. A window of 1
        /// accepts the previous, current and next step, which absorbs a phone clock
        /// that is a few seconds off without widening the guessable space much.
        ///
        /// <paramref name="lastAcceptedStep"/> makes a code single-use: only a step
        /// strictly newer than the last one accepted can match. Without it a code
        /// shoulder-surfed or captured in transit would stay valid for up to 90 seconds.
        /// Pass -1 when nothing has been accepted yet.
        ///
        /// Every candidate step is compared in constant time and none returns early, so
        /// timing does not reveal how many digits were right.
        /// </summary>
        public static bool Verify(
            byte[] secret, string? code, DateTimeOffset now, long lastAcceptedStep,
            out long matchedStep, int window = 1)
        {
            matchedStep = -1;
            string normalized = Normalize(code);
            if (normalized.Length != Digits || !normalized.All(char.IsAsciiDigit))
            {
                return false;
            }

            byte[] presented = Encoding.ASCII.GetBytes(normalized);
            long current = StepFor(now);
            bool matched = false;

            for (long step = current - window; step <= current + window; step++)
            {
                byte[] expected = Encoding.ASCII.GetBytes(Compute(secret, step));
                bool equal = CryptographicOperations.FixedTimeEquals(presented, expected);
                if (equal && step > lastAcceptedStep && step > matchedStep)
                {
                    matchedStep = step;
                    matched = true;
                }
            }

            return matched;
        }

        /// <summary>Strips the spaces and dashes users type when copying a code.</summary>
        public static string Normalize(string? code) =>
            new string((code ?? string.Empty).Where(c => c != ' ' && c != '-').ToArray());
    }
}
