using System.Security.Cryptography;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Generates cryptographically-secure, URL-safe opaque tokens. Used as the
    /// per-recipient tracking/form-access token — it carries no candidate PII.
    /// </summary>
    public static class SecureTokenGenerator
    {
        /// <summary>32 random bytes rendered as a 64-char hex string (URL-safe, fits nvarchar(200)).</summary>
        public static string Generate(int byteLength = 32)
        {
            byte[] buffer = RandomNumberGenerator.GetBytes(byteLength);
            return Convert.ToHexString(buffer);
        }
    }
}
