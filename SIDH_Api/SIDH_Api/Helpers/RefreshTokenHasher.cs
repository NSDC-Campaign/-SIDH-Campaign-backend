using System.Security.Cryptography;
using System.Text;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// One-way hash for refresh tokens at rest.
    ///
    /// A refresh token is a bearer credential: whoever holds one can mint new access
    /// tokens until it expires. Stored in clear, a read of the database (a backup, a
    /// leaked connection string, an over-broad query) is a read of every live
    /// session. Only a hash is stored, so the database holds nothing that can be
    /// replayed. The client still receives the original value once, at issue.
    ///
    /// The tokens are 64 random bytes, so a plain SHA-256 is sufficient — there is no
    /// low-entropy secret to brute-force, which is what salted, slow password hashes
    /// exist for (those are used for passwords, see <see cref="PasswordHasher"/>).
    ///
    /// The stored value carries a version prefix. That is what lets a row written
    /// before this change (a bare Base64 token) be told apart from a hash, and is why
    /// a caller may never be allowed to present a prefixed value as a token: it would
    /// match a stored hash directly. See <see cref="LooksHashed"/>.
    /// </summary>
    public static class RefreshTokenHasher
    {
        public const string Prefix = "h1:";

        /// <summary>The value stored for a given raw refresh token.</summary>
        public static string Hash(string rawToken)
        {
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(rawToken));
            return Prefix + Convert.ToHexStringLower(digest);
        }

        /// <summary>
        /// True when a presented value already has the stored-hash shape. Real tokens
        /// are Base64 and never contain a colon, so such a value is never legitimate.
        /// </summary>
        public static bool LooksHashed(string presented) =>
            presented.StartsWith(Prefix, StringComparison.Ordinal);
    }
}
