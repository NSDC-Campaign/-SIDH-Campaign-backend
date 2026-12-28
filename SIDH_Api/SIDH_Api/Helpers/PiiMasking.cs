using System.Globalization;
using System.Text.RegularExpressions;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Server-side masking of personally identifiable values before they enter an
    /// API response (security assessment finding 4, "PII Information Disclosure").
    ///
    /// The application already masked mobile numbers in the interface, but the
    /// response behind it carried the number in full — so the mask was decoration,
    /// removable by anyone reading the traffic. Masking has to happen before the
    /// value is serialised, because that is the only point at which the client
    /// genuinely never receives it.
    ///
    /// This is for values the client only needs to RECOGNISE, not use. Where a
    /// number must actually be dialled or messaged it is resolved from SIDH inside
    /// the server and handed straight to the gateway — it never passes through a
    /// response at all.
    /// </summary>
    public static partial class PiiMasking
    {
        /// <summary>
        /// Masks a phone number to its last four digits: "9818818891" becomes
        /// "******8891". Enough for an operator to tell two candidates apart or
        /// confirm they are looking at the right record, and useless to anyone
        /// intercepting the response.
        ///
        /// Short or malformed values are masked completely rather than partially:
        /// revealing four of six digits would give away most of the number.
        /// </summary>
        public static string? MaskPhone(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            string trimmed = value.Trim();

            // Count digits rather than characters so "+91 98188-18891" is judged on
            // its actual content, not its punctuation.
            int digits = trimmed.Count(char.IsDigit);
            const int Visible = 4;

            if (digits <= Visible + 2)
            {
                return new string('*', trimmed.Length);
            }

            // Keep the final four digits in place and replace everything before
            // them, so the value keeps a recognisable shape and length.
            int remaining = Visible;
            char[] masked = trimmed.ToCharArray();
            for (int i = masked.Length - 1; i >= 0; i--)
            {
                if (!char.IsDigit(masked[i]))
                {
                    continue;
                }

                if (remaining > 0)
                {
                    remaining--;
                    continue;
                }

                masked[i] = '*';
            }

            return new string(masked);
        }

        public const string HiddenNumber = "[number hidden]";
        public const string HiddenEmail = "[email hidden]";

        // Digits of any script (\d covers Hindi, Tamil… numerals), with at most two separators between them.
        [GeneratedRegex(@"\+?\d(?:[\s\-.()]{0,2}\d){8,}")]
        private static partial Regex LongNumber();

        // "a@b" with or without a dot covers emails and UPI ids; spaces around the @ count only when a dot follows.
        [GeneratedRegex(@"[\w.+\-]+@[\w\-]+(?:\.[\w\-]+)*|[\w.+\-]+\s{0,2}@\s{0,2}[\w\-]+(?:\.[\w\-]+)+")]
        private static partial Regex Email();

        /// <summary>
        /// Hides phone numbers and emails inside text a candidate typed, leaving the rest readable. Other long numbers
        /// (Aadhaar, account numbers) are hidden with them. Names cannot be recognised and are not touched.
        /// </summary>
        public static string? HideContacts(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return text;
            }

            string withoutEmails = Email().Replace(text, HiddenEmail);
            return LongNumber().Replace(withoutEmails, m => IsContactNumber(m.Value) ? HiddenNumber : m.Value);
        }

        // A run of 9 or more digits, or a spaced or dashed number shaped like a phone. A salary range such as
        // "10000-15000" is neither, so it stays.
        private static bool IsContactNumber(string match)
        {
            var digits = new List<int>();
            int run = 0;
            int longestRun = 0;
            foreach (char c in match)
            {
                if (char.IsDigit(c))
                {
                    digits.Add(CharUnicodeInfo.GetDecimalDigitValue(c));
                    longestRun = Math.Max(longestRun, ++run);
                }
                else
                {
                    run = 0;
                }
            }

            return longestRun >= 9 || match[0] == '+' || digits.Count >= 11 || (digits.Count == 10 && digits[0] >= 6);
        }

        /// <summary>
        /// Masks an email to its first character and domain: "kapil@example.com"
        /// becomes "k****@example.com". Anything that is not shaped like an address
        /// is masked in full rather than guessed at.
        /// </summary>
        public static string? MaskEmail(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return value;
            }

            string trimmed = value.Trim();
            int at = trimmed.IndexOf('@');
            if (at <= 0)
            {
                return new string('*', trimmed.Length);
            }

            string local = trimmed[..at];
            string domain = trimmed[at..];

            return local.Length == 1
                ? $"{local}***{domain}"
                : $"{local[0]}{new string('*', Math.Min(local.Length - 1, 6))}{domain}";
        }
    }
}
