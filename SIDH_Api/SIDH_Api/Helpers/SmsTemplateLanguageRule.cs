namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The language of a Tata Tele SMS template. Tata labels every template "en" and will not change that, so its label is
    /// ignored: the language is the word after the last "-" in the template's name ("Training PMKVY-Odia"), and the text
    /// must be in that language's letters. An unknown name is never taken as English.
    /// </summary>
    public static class SmsTemplateLanguageRule
    {
        /// <summary>Why a template whose name gives no language cannot be used.</summary>
        public const string UnknownName = "its name does not end in a language, such as \"-Hindi\" or \"-Eng\"";

        /// <summary>Spellings used in template names on the Tata portal, beyond the ones known for candidates.</summary>
        private static readonly Dictionary<string, string> NameSpellings = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Asaami"] = "as",
            ["Bang"] = "bn",
            ["Punj"] = "pa",
            ["Malyalam"] = "ml",
        };

        /// <summary>The languages, and the block of letters each is written in (none for English: Latin letters).</summary>
        private static readonly Dictionary<string, (string Name, int From, int To)> Letters = new(StringComparer.OrdinalIgnoreCase)
        {
            ["en"] = ("English", 0, 0),
            ["hi"] = ("Hindi", 0x0900, 0x097F),
            ["mr"] = ("Marathi", 0x0900, 0x097F),
            ["bn"] = ("Bengali", 0x0980, 0x09FF),
            ["as"] = ("Assamese", 0x0980, 0x09FF),
            ["pa"] = ("Punjabi", 0x0A00, 0x0A7F),
            ["gu"] = ("Gujarati", 0x0A80, 0x0AFF),
            ["or"] = ("Odia", 0x0B00, 0x0B7F),
            ["ta"] = ("Tamil", 0x0B80, 0x0BFF),
            ["te"] = ("Telugu", 0x0C00, 0x0C7F),
            ["kn"] = ("Kannada", 0x0C80, 0x0CFF),
            ["ml"] = ("Malayalam", 0x0D00, 0x0D7F),
            ["ur"] = ("Urdu", 0x0600, 0x06FF),
        };

        /// <summary>"hi" → "Hindi"; a code that is not known is returned in capitals, and null stays null.</summary>
        public static string? NameOf(string? code) =>
            string.IsNullOrWhiteSpace(code) ? null
            : Letters.TryGetValue(code.Trim(), out var language) ? language.Name : code.Trim().ToUpperInvariant();

        /// <summary>The language code a template's name ends in, or null when it does not end in a known one.</summary>
        public static string? FromName(string? templateName)
        {
            string name = templateName?.Trim() ?? string.Empty;
            int dash = name.LastIndexOfAny(new[] { '-', '\u2013', '\u2014' });
            if (dash < 0)
            {
                return null;
            }

            // The whole word must be a language: "-Eng" is one, "-Eng old" is not.
            string word = name[(dash + 1)..].Trim();
            if (word.Length == 0 || word.Any(c => char.IsWhiteSpace(c) || char.IsPunctuation(c)))
            {
                return null;
            }

            return NameSpellings.TryGetValue(word, out string? code) ? code : CandidateLanguage.Normalize(word);
        }

        /// <summary>
        /// Why the text cannot be in this language, in plain words; null when it can. Languages that share their letters
        /// (Hindi and Marathi, Bengali and Assamese) cannot be told apart here.
        /// </summary>
        public static string? TextProblem(string language, string text)
        {
            if (!Letters.TryGetValue(language.Trim(), out (string Name, int From, int To) wanted))
            {
                return $"its language '{language}' is not known here";
            }

            bool own = false;
            bool other = false;
            foreach (char c in text)
            {
                // The danda marks sit in the Hindi block but end sentences in most of these languages.
                bool indian = c is >= '\u0900' and <= '\u0D7F' and not ('\u0964' or '\u0965') || c is >= '\u0600' and <= '\u06FF';
                if (wanted.From == 0)
                {
                    own |= char.IsAsciiLetter(c);
                    other |= indian;
                }
                else if (c >= wanted.From && c <= wanted.To)
                {
                    own |= indian;
                }
                else
                {
                    other |= indian;
                }
            }

            return own && !other ? null : $"it is listed as {wanted.Name}, but its text is not in {wanted.Name} letters";
        }
    }
}
