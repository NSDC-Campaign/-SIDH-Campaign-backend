using System.Text;
using System.Text.RegularExpressions;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Validates an uploaded form template. The template must be BODY-only markup:
    /// no scripts, inline handlers, external resources, styles, or document tags.
    /// </summary>
    public static partial class HtmlFormValidator
    {
        public const long MaxBytes = 2 * 1024 * 1024; // 2 MB

        /// <summary>
        /// Field-name terms a form template may not collect. Form answers are stored
        /// in a schema-free table, so without this rule a template that asks for an
        /// Aadhaar or PAN number would be accepted and the number saved. The list is
        /// overridable through the <c>Forms:DisallowedFields</c> configuration key, and
        /// editing it is the record of a deliberate decision to collect a new kind of
        /// data. Terms must be lower-case letters and digits only.
        /// </summary>
        public static readonly string[] DefaultDisallowedFields =
        {
            "aadhaar", "aadhar", "uid", "pan", "passport", "voter", "dob", "birth",
            "account", "ifsc", "card", "cvv", "password", "ssn",
        };

        public static (bool Ok, string? Error) Validate(string html, IEnumerable<string>? disallowedFields = null)
        {
            if (string.IsNullOrWhiteSpace(html))
            {
                return (false, "The form template is empty.");
            }

            if (Encoding.UTF8.GetByteCount(html) > MaxBytes)
            {
                return (false, "The form template exceeds the 2 MB limit.");
            }

            if (ForbiddenTags().IsMatch(html))
            {
                return (false, "Forbidden tag found. script, iframe, object, embed, style, link, html, head, body, base and meta are not allowed.");
            }

            if (JavascriptScheme().IsMatch(html))
            {
                return (false, "javascript: URIs are not allowed.");
            }

            if (InlineHandler().IsMatch(html))
            {
                return (false, "Inline event handlers (onclick, onchange, onkeyup, …) are not allowed.");
            }

            if (ExternalResource().IsMatch(html))
            {
                return (false, "External resources are not allowed (no CDN / http(s) / protocol-relative src or href).");
            }

            if (html.Count(c => c == '<') != html.Count(c => c == '>'))
            {
                return (false, "The HTML appears malformed (unbalanced angle brackets).");
            }

            string? restricted = FindRestrictedField(html, disallowedFields ?? DefaultDisallowedFields);
            if (restricted is not null)
            {
                return (false, restricted);
            }

            return (true, null);
        }

        /// <summary>
        /// Looks at the <c>name</c> and <c>id</c> of every input, select and textarea.
        /// Each is split into words (camelCase and punctuation boundaries), so
        /// "DateOfBirth" and "date_of_birth" both yield "date", "of", "birth". A short
        /// term must equal one of those words — so "pan" does not match "company" or
        /// "expand" — while a long, distinctive term (six or more characters, such as
        /// "aadhaar") may also match inside the joined name, catching "aadhaarnumber".
        /// Returns an error message, or null when no field is restricted.
        /// </summary>
        private static string? FindRestrictedField(string html, IEnumerable<string> disallowed)
        {
            string[] terms = disallowed
                .Select(t => new string((t ?? string.Empty).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()))
                .Where(t => t.Length > 0)
                .Distinct()
                .ToArray();
            if (terms.Length == 0)
            {
                return null;
            }

            foreach (Match element in FormControl().Matches(html))
            {
                foreach (Match attribute in NameOrId().Matches(element.Value))
                {
                    string identifier = attribute.Groups[2].Value;
                    string[] words = SplitIntoWords(identifier);
                    string joined = string.Concat(words);

                    foreach (string term in terms)
                    {
                        bool hit = words.Contains(term) || (term.Length >= 6 && joined.Contains(term));
                        if (hit)
                        {
                            string shown = identifier.Length > 60 ? identifier[..60] + "…" : identifier;
                            return $"The field '{shown}' appears to collect a restricted identifier ('{term}'). "
                                   + "Government IDs, dates of birth and bank or card details may not be collected through form templates.";
                        }
                    }
                }
            }

            return null;
        }

        private static string[] SplitIntoWords(string identifier)
        {
            // Break camelCase ("dateOfBirth"), then on anything that is not a letter or digit.
            // The second pattern separates an acronym from the word after it ("PANNumber" -> "PAN Number").
            string spaced = CamelBoundary().Replace(identifier, "$1 $2");
            spaced = AcronymBoundary().Replace(spaced, "$1 $2");
            return NonAlphanumeric().Split(spaced.ToLowerInvariant())
                .Where(w => w.Length > 0)
                .ToArray();
        }

        [GeneratedRegex(@"<\s*(input|select|textarea)\b[^>]*>", RegexOptions.IgnoreCase)]
        private static partial Regex FormControl();

        [GeneratedRegex(@"\b(name|id)\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
        private static partial Regex NameOrId();

        [GeneratedRegex(@"([a-z0-9])([A-Z])")]
        private static partial Regex CamelBoundary();

        [GeneratedRegex(@"([A-Z]+)([A-Z][a-z])")]
        private static partial Regex AcronymBoundary();

        [GeneratedRegex(@"[^a-z0-9]+")]
        private static partial Regex NonAlphanumeric();

        [GeneratedRegex(@"<\s*/?\s*(script|iframe|object|embed|style|link|html|head|body|base|meta)\b", RegexOptions.IgnoreCase)]
        private static partial Regex ForbiddenTags();

        [GeneratedRegex(@"javascript\s*:", RegexOptions.IgnoreCase)]
        private static partial Regex JavascriptScheme();

        [GeneratedRegex(@"\son[a-z]+\s*=", RegexOptions.IgnoreCase)]
        private static partial Regex InlineHandler();

        [GeneratedRegex(@"(src|href)\s*=\s*[""']?\s*(https?:)?//", RegexOptions.IgnoreCase)]
        private static partial Regex ExternalResource();
    }
}
