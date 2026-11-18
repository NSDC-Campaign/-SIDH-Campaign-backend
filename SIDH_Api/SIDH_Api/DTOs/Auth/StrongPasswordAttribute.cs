using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Auth
{
    /// <summary>
    /// Password strength rule for a NEW password: at least three of the four
    /// character classes (upper-case, lower-case, digit, symbol). Length is enforced
    /// separately by <see cref="StringLengthAttribute"/> (8 to 128), so this checks
    /// composition only.
    ///
    /// Deliberately a composition rule rather than a long list of forbidden
    /// patterns: it is simple to state to a user, easy to mirror in the browser, and
    /// cheap to evaluate. It does not stop a common word with a digit appended, so it
    /// complements, rather than replaces, the sign-in throttling and account lockout.
    /// </summary>
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
    public sealed class StrongPasswordAttribute : ValidationAttribute
    {
        public const int RequiredClasses = 3;

        public const string Message =
            "Password must include at least three of: upper-case letter, lower-case letter, number, symbol.";

        public StrongPasswordAttribute() : base(Message)
        {
        }

        public override bool IsValid(object? value)
        {
            // Null/empty is left to [Required]; this attribute only judges composition.
            if (value is not string password || password.Length == 0)
            {
                return true;
            }

            return CountClasses(password) >= RequiredClasses;
        }

        /// <summary>Number of distinct character classes present (0 to 4).</summary>
        public static int CountClasses(string password)
        {
            bool upper = false, lower = false, digit = false, other = false;
            foreach (char c in password)
            {
                if (char.IsUpper(c)) upper = true;
                else if (char.IsLower(c)) lower = true;
                else if (char.IsDigit(c)) digit = true;
                else other = true;
            }

            return (upper ? 1 : 0) + (lower ? 1 : 0) + (digit ? 1 : 0) + (other ? 1 : 0);
        }
    }
}
