using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The "set your password" link a new user gets by e-mail, with nothing extra stored in the database.
    ///
    /// Until the user has chosen a password, their PasswordHash holds a random placeholder that no password can match;
    /// that is also how an account is known to be waiting for its first sign-in. The link is signed over the user, its
    /// expiry and that placeholder, so it stops working as soon as a password is set (single use) or a new link is
    /// sent (which makes a new placeholder). The signing key is derived for this one purpose, so nothing else signed
    /// by the app can be passed off as an invitation, or the reverse.
    /// </summary>
    public static class UserInvites
    {
        public static readonly TimeSpan Lifetime = TimeSpan.FromDays(3);

        private const string PlaceholderPrefix = "invited:";
        private const string TokenPrefix = "inv1.";

        /// <summary>A value for PasswordHash that no password matches (it is not in the hash format at all).</summary>
        public static string NewPlaceholder() =>
            PlaceholderPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

        /// <summary>True while the user has never set a password.</summary>
        public static bool IsPending(string? passwordHash) =>
            passwordHash?.StartsWith(PlaceholderPrefix, StringComparison.Ordinal) == true;

        public static bool LooksLikeInvite(string? token) =>
            token?.StartsWith(TokenPrefix, StringComparison.Ordinal) == true;

        public static string CreateToken(int userId, string placeholder, string signingKey, DateTimeOffset now)
        {
            long expires = now.Add(Lifetime).ToUnixTimeSeconds();
            return string.Create(CultureInfo.InvariantCulture,
                $"{TokenPrefix}{userId}.{expires}.{Convert.ToHexString(Sign(userId, expires, placeholder, signingKey))}");
        }

        /// <summary>Whom the link claims to be for. Proves nothing: check it with <see cref="IsValid"/>.</summary>
        public static bool TryReadUserId(string? token, out int userId)
        {
            userId = 0;
            return TryParse(token, out userId, out _, out _);
        }

        public static bool IsValid(string? token, int userId, string? passwordHash, string signingKey, DateTimeOffset now) =>
            IsPending(passwordHash)
            && TryParse(token, out int claimed, out long expires, out byte[] signature)
            && claimed == userId
            && now.ToUnixTimeSeconds() < expires
            && CryptographicOperations.FixedTimeEquals(signature, Sign(userId, expires, passwordHash!, signingKey));

        private static bool TryParse(string? token, out int userId, out long expires, out byte[] signature)
        {
            userId = 0;
            expires = 0;
            signature = Array.Empty<byte>();
            if (!LooksLikeInvite(token))
            {
                return false;
            }

            string[] parts = token!.Split('.');
            if (parts.Length != 4
                || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out userId)
                || !long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out expires))
            {
                return false;
            }

            try
            {
                signature = Convert.FromHexString(parts[3]);
                return true;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static byte[] Sign(int userId, long expires, string placeholder, string signingKey)
        {
            byte[] key = HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingKey), Encoding.UTF8.GetBytes("sidh-user-invite-signing-v1"));
            return HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(
                string.Create(CultureInfo.InvariantCulture, $"{userId}|{expires}|{placeholder}")));
        }
    }
}
