using System.Text.RegularExpressions;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Makes a request path safe to write to a log.
    ///
    /// A candidate's form link is a bearer credential: whoever holds the code can open the
    /// form (with the candidate's name, state, course and so on pre-filled) and submit
    /// answers in their name. The code travels in the URL path (/api/forms/token/{code}), and
    /// request logging writes the path, so every candidate who opened a form left a working
    /// link in the log file, which is then retained for over a year. The code is replaced
    /// before it is logged.
    ///
    /// Two layers, so a new route cannot quietly reintroduce the leak:
    ///  1. the routes known to carry a credential are redacted by name;
    ///  2. any other path segment that looks like a credential (long, with no separators
    ///     other than - and _) is redacted too. Real route words and numeric ids are well
    ///     under that length, and file names carry an extension, so they are untouched.
    /// </summary>
    public static partial class LogRedaction
    {
        public const string Placeholder = "[redacted]";

        /// <summary>Segments of this many characters or more, made only of letters, digits, - and _, are treated as credentials.</summary>
        private const int CredentialLikeLength = 20;

        [GeneratedRegex(@"^(?<prefix>/api/(?:forms/token|track/form-submitted)/)[^/?#]+", RegexOptions.IgnoreCase)]
        private static partial Regex KnownCredentialRoutes();

        [GeneratedRegex(@"(?<=/)[A-Za-z0-9_-]{20,}(?=/|$)")]
        private static partial Regex CredentialLikeSegment();

        public static string Path(PathString path) => Path(path.Value);

        public static string Path(string? path)
        {
            if (string.IsNullOrEmpty(path))
            {
                return string.Empty;
            }

            string redacted = KnownCredentialRoutes().Replace(path, "${prefix}" + Placeholder);
            return CredentialLikeSegment().Replace(redacted, Placeholder);
        }
    }
}
