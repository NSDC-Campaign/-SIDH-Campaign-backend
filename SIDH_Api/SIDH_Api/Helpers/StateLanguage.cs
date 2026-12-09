namespace SIDH_Api.Helpers
{
    public static class StateLanguage
    {
        /// <summary>The candidate's language from the State table (state name to language code), defaulting to English.</summary>
        public static string Resolve(string? state, IReadOnlyDictionary<string, string?> stateLanguageMap)
        {
            if (!string.IsNullOrWhiteSpace(state)
                && stateLanguageMap.TryGetValue(state, out string? language)
                && !string.IsNullOrWhiteSpace(language))
            {
                return language;
            }

            return "en";
        }
    }
}
