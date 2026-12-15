using System.Security.Cryptography;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The short random code at the end of a candidate's form link, e.g. nsdcpmkvy4.in/f/k7m2xq9bh4tw.
    ///
    /// One code per campaign recipient (one campaign + one candidate), kept in CampaignRecipients.Token, so the same
    /// candidate gets a different code in every campaign and the form knows which campaign it belongs to. The code
    /// carries nothing about the candidate: it is only looked up.
    ///
    /// 12 characters from 31 (lower-case letters and digits, without the look-alikes i, l, o, 0 and 1), so it is easy
    /// to read and type on a phone. That is about 7.9 × 10^17 possible codes: with 20 lakh live links, one guess hits
    /// one of them about once in 4 lakh crore tries. The database keeps every code unique (a unique index on Token).
    /// </summary>
    public static class ShortLinkCode
    {
        public const int Length = 12;

        public const string Alphabet = "abcdefghjkmnpqrstuvwxyz23456789";

        /// <summary>A new random code.</summary>
        public static string New() => RandomNumberGenerator.GetString(Alphabet, Length);

        /// <summary>
        /// Whether a value has the shape of a short code (any letter case, as a phone may change it). The form lookup
        /// uses this to read the code in lower case.
        /// </summary>
        public static bool IsShortCode(string? value)
        {
            if (value is null || value.Length != Length)
            {
                return false;
            }

            foreach (char c in value)
            {
                if (!Alphabet.Contains(char.ToLowerInvariant(c)))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>The code as stored: lower case when it has the short-code shape, otherwise unchanged.</summary>
        public static string Normalize(string value) => IsShortCode(value) ? value.ToLowerInvariant() : value;
    }
}
