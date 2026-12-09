using SIDH_Api.Integrations.Sidh;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// A candidate's language: their own preferred language when the data gives one we recognise, otherwise their
    /// state's language (the States table), otherwise English. Used both to pick who a campaign targets and which
    /// language the message and the form are sent in, so the two always agree.
    /// </summary>
    public static class CandidateLanguage
    {
        /// <summary>Names, codes and native spellings, all lower case, to the language code the app uses.</summary>
        private static readonly Dictionary<string, string> Known = Build(
            ("en", new[] { "en", "eng", "english" }),
            ("hi", new[] { "hi", "hin", "hindi", "हिन्दी", "हिंदी" }),
            ("bn", new[] { "bn", "ben", "bengali", "bangla", "বাংলা" }),
            ("mr", new[] { "mr", "mar", "marathi", "मराठी" }),
            ("gu", new[] { "gu", "guj", "gujarati", "ગુજરાતી" }),
            ("pa", new[] { "pa", "pan", "punjabi", "panjabi", "ਪੰਜਾਬੀ" }),
            ("or", new[] { "or", "ori", "od", "odia", "oriya", "ଓଡ଼ିଆ", "ଓଡିଆ" }),
            ("as", new[] { "as", "asm", "assamese", "অসমীয়া" }),
            ("te", new[] { "te", "tel", "telugu", "తెలుగు" }),
            ("ta", new[] { "ta", "tam", "tamil", "தமிழ்" }),
            ("kn", new[] { "kn", "kan", "kannada", "ಕನ್ನಡ" }),
            ("ml", new[] { "ml", "mal", "malayalam", "മലയാളം" }),
            ("ur", new[] { "ur", "urd", "urdu", "اردو" }));

        /// <summary>The language codes the app recognises.</summary>
        public static IReadOnlyCollection<string> Codes { get; } = Known.Values.Distinct().ToArray();

        /// <summary>
        /// The language code for a value as a spreadsheet or API may hold it ("Hindi", "HINDI", "hi", "hi-IN",
        /// "हिंदी"), or null when it is blank or not recognised. When a cell lists several ("Hindi, English"), the first
        /// is taken.
        /// </summary>
        public static string? Normalize(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            string first = value.Split(new[] { ',', ';', '/', '|', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .FirstOrDefault() ?? string.Empty;
            string key = first.Trim().ToLowerInvariant();
            if (Known.TryGetValue(key, out string? code))
            {
                return code;
            }

            // Locale forms such as "hi-IN" or "hi_IN".
            int cut = key.IndexOfAny(new[] { '-', '_', ' ', '(' });
            return cut > 0 && Known.TryGetValue(key[..cut].Trim(), out code) ? code : null;
        }

        /// <summary>The candidate's language: preferred, else their state's, else English.</summary>
        public static string Resolve(SidhCandidate candidate, IReadOnlyDictionary<string, string?> stateLanguageMap) =>
            Normalize(candidate.LanguagePreference) ?? StateLanguage.Resolve(candidate.State?.Trim(), stateLanguageMap);

        private static Dictionary<string, string> Build(params (string Code, string[] Names)[] languages)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach ((string code, string[] names) in languages)
            {
                foreach (string name in names)
                {
                    map[name] = code;
                }
            }

            return map;
        }
    }
}
