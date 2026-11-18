using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Single-use recovery codes for a user who has lost their authenticator.
    ///
    /// Each code is 80 random bits shown as four groups of four characters
    /// (XXXX-XXXX-XXXX-XXXX). They are shown ONCE, at enrolment, and only a SHA-256
    /// hash of each is stored: with that much entropy a fast hash is sufficient (there is
    /// nothing to brute-force), and a database read yields nothing that can be typed
    /// into the sign-in page. A code is removed the moment it is used.
    /// </summary>
    public static class RecoveryCodes
    {
        private const string HashPrefix = "r1:";
        public const int CodeLength = 16;

        /// <summary>New codes in display form, paired with the hash list to store.</summary>
        public static (IReadOnlyList<string> Codes, string StoredJson) Generate(int count)
        {
            var codes = new List<string>(count);
            var hashes = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                string raw = Base32Url.Encode(RandomNumberGenerator.GetBytes(10)); // 80 bits -> 16 characters
                codes.Add($"{raw[..4]}-{raw[4..8]}-{raw[8..12]}-{raw[12..16]}");
                hashes.Add(Hash(raw));
            }

            return (codes, JsonSerializer.Serialize(hashes));
        }

        /// <summary>True when a value has the shape of a recovery code (16 letters/digits once dashes and spaces are removed).</summary>
        public static bool LooksLikeRecoveryCode(string? value)
        {
            string normalized = Normalize(value);
            return normalized.Length == CodeLength && normalized.All(char.IsAsciiLetterOrDigit);
        }

        /// <summary>
        /// Removes the matching code from the stored list. Every stored hash is compared in
        /// constant time with no early exit, so timing does not reveal which entry matched.
        /// </summary>
        public static bool TryConsume(string? storedJson, string presented, out string remainingJson, out int remaining)
        {
            remainingJson = storedJson ?? "[]";
            remaining = 0;

            List<string> hashes = ParseHashes(storedJson);
            remaining = hashes.Count;
            if (hashes.Count == 0 || !LooksLikeRecoveryCode(presented))
            {
                return false;
            }

            byte[] probe = Encoding.ASCII.GetBytes(Hash(Normalize(presented)));
            int matchIndex = -1;
            for (int i = 0; i < hashes.Count; i++)
            {
                bool equal = CryptographicOperations.FixedTimeEquals(probe, Encoding.ASCII.GetBytes(hashes[i]));
                if (equal && matchIndex < 0)
                {
                    matchIndex = i;
                }
            }

            if (matchIndex < 0)
            {
                return false;
            }

            hashes.RemoveAt(matchIndex);
            remainingJson = JsonSerializer.Serialize(hashes);
            remaining = hashes.Count;
            return true;
        }

        public static int Count(string? storedJson) => ParseHashes(storedJson).Count;

        private static List<string> ParseHashes(string? json)
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<string>();
            }

            try
            {
                return JsonSerializer.Deserialize<List<string>>(json) ?? new List<string>();
            }
            catch (JsonException)
            {
                return new List<string>();
            }
        }

        private static string Normalize(string? value) =>
            new string((value ?? string.Empty).Where(c => c != '-' && c != ' ').ToArray()).ToUpperInvariant();

        private static string Hash(string normalized) =>
            HashPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }
}
