using System.Globalization;
using System.Text.RegularExpressions;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// A form's field names and answers in words, exactly as the website shows them (humanize.pipe.ts and answer.pipe.ts):
    /// change both together, or an exported file and the page will not read the same.
    /// </summary>
    public static partial class FieldWords
    {
        /// <summary>"ActivelySeekingEmployment" → "Actively seeking employment", "IVRConsent" → "IVR consent".</summary>
        public static string Key(string? key)
        {
            if (string.IsNullOrEmpty(key))
            {
                return string.Empty;
            }

            string text = Separators().Replace(key, " ");
            text = WordStart().Replace(text, "$1 $2");
            text = AcronymEnd().Replace(text, "$1 $2").Trim();
            return string.Join(' ', Spaces().Split(text).Select((word, i) =>
                Acronym().IsMatch(word) || word.Length == 0 ? word
                : i == 0 ? char.ToUpperInvariant(word[0]) + word[1..].ToLowerInvariant()
                : word.ToLowerInvariant()));
        }

        /// <summary>The form's own wording for a stored answer; else only joined-up words ("YesDirectly") are split.</summary>
        public static string? Answer(string? value, string field, IReadOnlyDictionary<string, Dictionary<string, string>> choices)
        {
            if (string.IsNullOrEmpty(value))
            {
                return null;
            }

            return choices.TryGetValue(field, out Dictionary<string, string>? wording) && wording.TryGetValue(value, out string? text)
                ? text
                : JoinedWords().IsMatch(value) ? Key(value) : value;
        }

        /// <summary>
        /// The answer as a spreadsheet cell: a whole number or a date is typed as one, so it can be added up and sorted.
        /// Numbers with a leading zero or more than nine digits are codes, not amounts, and stay text.
        /// </summary>
        public static object? Cell(string? value, string field, IReadOnlyDictionary<string, Dictionary<string, string>> choices)
        {
            string? text = Answer(value, field, choices);
            if (text is null || value is null)
            {
                return null;
            }

            // A score whose wording only explains the number ("5 — Very satisfied") stays a number, like the scores between.
            if (WholeNumber().IsMatch(value) && text.StartsWith(value, StringComparison.Ordinal)
                && (text.Length == value.Length || !char.IsLetterOrDigit(text[value.Length])))
            {
                return int.Parse(value, CultureInfo.InvariantCulture);
            }

            if (text != value)
            {
                return text;
            }

            return DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : text;
        }

        [GeneratedRegex("[_-]+")]
        private static partial Regex Separators();

        [GeneratedRegex("([a-z0-9])([A-Z])")]
        private static partial Regex WordStart();

        [GeneratedRegex("([A-Z]+)([A-Z][a-z])")]
        private static partial Regex AcronymEnd();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();

        [GeneratedRegex("^[A-Z0-9]{2,}$")]
        private static partial Regex Acronym();

        [GeneratedRegex("^([A-Z][a-z]+){2,}$")]
        private static partial Regex JoinedWords();

        [GeneratedRegex(@"^(0|[1-9][0-9]{0,8})\z")]
        private static partial Regex WholeNumber();
    }
}
