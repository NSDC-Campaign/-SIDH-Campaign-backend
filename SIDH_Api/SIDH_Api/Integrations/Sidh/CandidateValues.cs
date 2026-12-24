using System.Globalization;
using System.Text;

namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// Cleans the values of candidate records: phone numbers with +91, a leading 0, spaces or Excel's 9.87E+09 form;
    /// dates as Excel day numbers or day-first Indian dates; state names in another case or with "&amp;" for "and". A
    /// phone that is not a valid Indian mobile number gives nothing, so the candidate is never sent to (the senders skip
    /// a candidate with no number).
    /// </summary>
    public static class CandidateValues
    {
        // Old or common spellings, matched after Key() has cleaned both sides.
        private static readonly Dictionary<string, string> StateAliases = new(StringComparer.Ordinal)
        {
            ["orissa"] = "odisha",
            ["pondicherry"] = "puducherry",
            ["uttaranchal"] = "uttarakhand",
            ["nctofdelhi"] = "delhi",
            ["newdelhi"] = "delhi",
            ["jandk"] = "jammuandkashmir",
            // NSDC writes "THE DADRA AND NAGAR HAVELI AND DAMAN AND DIU"; the State list may or may not have the "The"
            // (Scripts/2026-12-18_StateCodes.sql adds it). Each spelling falls back to the other, and the two former
            // territories map to the merged one.
            ["thedadraandnagarhavelianddamananddiu"] = "dadraandnagarhavelianddamananddiu",
            ["dadraandnagarhavelianddamananddiu"] = "thedadraandnagarhavelianddamananddiu",
            ["dadraandnagarhaveli"] = "thedadraandnagarhavelianddamananddiu",
            ["damananddiu"] = "thedadraandnagarhavelianddamananddiu",
        };

        private static readonly string[] DayFirstFormats =
        {
            "d/M/yyyy", "d-M-yyyy", "d.M.yyyy", "d-MMM-yyyy", "d MMM yyyy", "d-MMM-yy", "d/M/yy",
            "d/M/yyyy H:mm", "d/M/yyyy H:mm:ss", "d-M-yyyy H:mm:ss",
        };

        /// <summary>The active States list (name to id) keyed by <see cref="Key"/>, for <see cref="MatchState"/>.</summary>
        public static Dictionary<string, (string Name, int Id)> StateIndex(IReadOnlyDictionary<string, int> stateIdByName)
        {
            var states = new Dictionary<string, (string Name, int Id)>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, int> s in stateIdByName)
            {
                states[Key(s.Key)] = (s.Key, s.Value);
            }

            return states;
        }

        /// <summary>
        /// The state a name refers to, ignoring case, spaces, punctuation and "&amp;" for "and", and accepting old
        /// spellings (Orissa, Pondicherry...). Null when no active state matches.
        /// </summary>
        public static (string Name, int Id)? MatchState(IReadOnlyDictionary<string, (string Name, int Id)> index, string? rawState)
        {
            if (Clean(rawState) is not string raw)
            {
                return null;
            }

            string key = Key(raw);
            if (index.TryGetValue(key, out (string Name, int Id) match))
            {
                return match;
            }

            if (StateAliases.TryGetValue(key, out string? alias))
            {
                if (index.TryGetValue(alias, out match))
                {
                    return match;
                }

                // The two former Dadra and Daman territories, where the list has the merged one without "The".
                if (StateAliases.TryGetValue(alias, out string? second) && index.TryGetValue(second, out match))
                {
                    return match;
                }
            }

            return null;
        }

        /// <summary>Trimmed text with inner runs of spaces made single; null when empty.</summary>
        public static string? Clean(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            return string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }

        /// <summary>
        /// A valid Indian mobile number as +91 and 10 digits (first digit 6 to 9), or null. Accepts +91, 91 or 0 in
        /// front, spaces and dashes, and Excel's scientific form when it still holds every digit (9.876543210E+9).
        /// </summary>
        public static string? Phone(string? value)
        {
            string? text = Clean(value);
            if (text is null)
            {
                return null;
            }

            string digits;
            int e = text.IndexOfAny(new[] { 'E', 'e' });
            if (e > 0 && decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal number))
            {
                // 9.87654E+09 is a rounded display: digits were lost and the number would be someone else's.
                int shown = text[..e].Where(char.IsDigit).SkipWhile(c => c == '0').Count();
                if (shown < 10 || number != decimal.Truncate(number) || number <= 0)
                {
                    return null;
                }

                digits = decimal.Truncate(number).ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                // "9876543210.0" is how a number column sometimes arrives as text.
                if (text.EndsWith(".0", StringComparison.Ordinal))
                {
                    text = text[..^2];
                }

                digits = new string(text.Where(char.IsDigit).ToArray());
            }

            if (digits.Length == 12 && digits.StartsWith("91", StringComparison.Ordinal))
            {
                digits = digits[2..];
            }
            else if (digits.Length == 11 && digits[0] == '0')
            {
                digits = digits[1..];
            }

            return digits.Length == 10 && digits[0] >= '6' ? "+91" + digits : null;
        }

        /// <summary>
        /// A date from ISO text (2025-11-14, with or without a time), an Excel day number (45975), or a day-first
        /// Indian date (14/11/2025, 14-Nov-2025). Day-first is right for data from India; the SIDH API reader
        /// refuses it instead, because there the format is NSDC's to state.
        /// </summary>
        public static DateOnly? Date(string? value)
        {
            string? text = Clean(value);
            if (text is null)
            {
                return null;
            }

            if (DateTime.TryParseExact(text, new[] { "yyyy-MM-dd", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.fffffff", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd" },
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime iso))
            {
                return DateOnly.FromDateTime(iso);
            }

            // Excel stores a date as days since 30 Dec 1899; 20000 to 80000 covers 1954 to 2119.
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double serial)
                && serial is >= 20000 and <= 80000)
            {
                return DateOnly.FromDateTime(DateTime.FromOADate(Math.Floor(serial)));
            }

            if (DateTime.TryParseExact(text, DayFirstFormats, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out DateTime dayFirst))
            {
                return DateOnly.FromDateTime(dayFirst);
            }

            return null;
        }

        /// <summary>A state name reduced for matching: lower case, "&amp;" read as "and", only letters kept.</summary>
        public static string Key(string name)
        {
            var sb = new StringBuilder(name.Length + 4);
            foreach (char ch in name.ToLowerInvariant().Replace("&", "and", StringComparison.Ordinal))
            {
                if (char.IsLetter(ch))
                {
                    sb.Append(ch);
                }
            }

            return sb.ToString();
        }
    }
}
