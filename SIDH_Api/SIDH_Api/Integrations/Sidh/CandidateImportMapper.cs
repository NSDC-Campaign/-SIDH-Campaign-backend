using System.Globalization;
using System.Text;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;

namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>What one read of the imported candidates kept and skipped. Counts only: no names or numbers.</summary>
    public sealed class CandidateImportStats
    {
        public int Rows { get; set; }
        public int Kept { get; set; }
        public int NoCandidateId { get; set; }
        public int Duplicates { get; set; }
        public int BadPhone { get; set; }
        public int BadDate { get; set; }

        /// <summary>Language values (not personal data) that match no known language, with how many candidates carry each.</summary>
        public Dictionary<string, int> UnknownLanguages { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>State names (not personal data) that match no active state, with how many candidates carry each.</summary>
        public Dictionary<string, int> UnmatchedStates { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Turns rows loaded from a client file into candidates, cleaning what spreadsheets get wrong: phone numbers with
    /// +91, a leading 0, spaces or Excel's 9.87E+09 form; dates as Excel day numbers or day-first Indian dates; state
    /// names in another case or with "&amp;" for "and". A row without a candidate_id is skipped; a candidate_id loaded
    /// more than once keeps the row loaded last; a phone that is not a valid Indian mobile number is left empty, so the
    /// candidate is never sent to (the senders skip a candidate with no number).
    /// </summary>
    public static class CandidateImportMapper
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

        /// <summary>
        /// Maps the rows (in load order) to candidates. <paramref name="stateIdByName"/> is the active States list
        /// (name to id); a matched candidate carries the list's own spelling of the name and its id.
        /// </summary>
        public static IReadOnlyList<SidhCandidate> Map(
            IReadOnlyList<CandidateImport> rows, IReadOnlyDictionary<string, int> stateIdByName, CandidateImportStats stats)
        {
            Dictionary<string, (string Name, int Id)> states = StateIndex(stateIdByName);

            // Last row wins for a candidate_id loaded twice; the order of first appearance is kept.
            var byId = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var result = new List<SidhCandidate>(rows.Count);
            stats.Rows = rows.Count;

            foreach (CandidateImport row in rows)
            {
                string? id = Clean(row.CandidateId);
                if (id is null)
                {
                    stats.NoCandidateId++;
                    continue;
                }

                string? phone = Phone(row.Phone);
                if (phone is null && Clean(row.Phone) is not null)
                {
                    stats.BadPhone++;
                }

                string? rawState = Clean(row.CandidateState) ?? Clean(row.TcState);
                string? stateName = rawState;
                int? stateId = null;
                if (rawState is not null)
                {
                    if (MatchState(states, rawState) is (string Name, int Id) match)
                    {
                        stateName = match.Name;
                        stateId = match.Id;
                    }
                    else
                    {
                        stats.UnmatchedStates[rawState] = stats.UnmatchedStates.GetValueOrDefault(rawState) + 1;
                    }
                }

                string? certifiedText = Clean(row.FirstCertifiedDate) ?? Clean(row.TcCDate);
                DateOnly? certified = Date(certifiedText);
                if (certified is null && certifiedText is not null)
                {
                    stats.BadDate++;
                }

                // Their preferred language as a code; a value we do not recognise is counted and then ignored, so their
                // state's language is used instead.
                string? rawLanguage = Clean(row.PreferredLanguage);
                string? language = CandidateLanguage.Normalize(rawLanguage);
                if (rawLanguage is not null && language is null)
                {
                    stats.UnknownLanguages[rawLanguage] = stats.UnknownLanguages.GetValueOrDefault(rawLanguage) + 1;
                }

                var candidate = new SidhCandidate
                {
                    ReferenceId = id,
                    FullName = Clean(row.CandidateName),
                    MobileNumber = phone,
                    Gender = Clean(row.Gender),
                    State = stateName,
                    StateId = stateId,
                    District = Clean(row.TcDistrict),
                    Course = Clean(row.JobRole),
                    CertificationDate = certified,
                    TrainingPartner = Clean(row.TpName),
                    TrainingCentre = Clean(row.TcName),
                    LanguagePreference = language,
                };

                if (byId.TryGetValue(id, out int at))
                {
                    stats.Duplicates++;
                    result[at] = candidate;
                }
                else
                {
                    byId[id] = result.Count;
                    result.Add(candidate);
                }
            }

            stats.Kept = result.Count;
            return result;
        }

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
        /// Indian date (14/11/2025, 14-Nov-2025). Day-first is right for a client file from India; the SIDH API reader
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
