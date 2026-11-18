namespace SIDH_Api.Helpers
{
    /// <summary>
    /// What may be changed when a person's submitted answers are corrected, kept free of the database so the rules can be
    /// tested on their own. Only answers are corrected here. The name and phone number come from the Client's candidate
    /// directory and are corrected there; the consent given or withdrawn is its own evidence and is never edited.
    /// </summary>
    public static class CorrectionRules
    {
        public const int MaxChanges = 50;
        public const int MaxValueLength = 2000;
        public const int MaxReasonLength = 300;
        public const int MinReasonLength = 5;

        /// <summary>The consent tick-box is recorded in the consent records; changing the answer would not change the evidence.</summary>
        public const string ConsentField = "Consent";

        public sealed record Requested(string Field, string? NewValue);

        public sealed record Planned(string Field, string? OldValue, string? NewValue);

        public sealed record Plan(IReadOnlyList<Planned> Changes, IReadOnlyList<string> Unchanged, string? Error);

        /// <summary>The reason must be a real sentence of a few words, not blank, and short enough to be a note.</summary>
        public static string? CheckReason(string? reason)
        {
            string text = (reason ?? string.Empty).Trim();
            if (text.Length < MinReasonLength)
            {
                return "Say why the answer is being corrected (a few words). Do not type the person's name, number or the answer itself.";
            }

            return text.Length > MaxReasonLength ? $"The reason can be at most {MaxReasonLength} characters." : null;
        }

        /// <summary>An empty value means "clear the answer"; surrounding spaces never count as a change.</summary>
        public static string? NormaliseValue(string? value)
        {
            string? text = value?.Trim();
            return string.IsNullOrEmpty(text) ? null : text;
        }

        /// <summary>
        /// Turns the requested changes into the list to apply, against the answers the response holds now
        /// (<paramref name="current"/>, field -> value) and the fields this form is known to have (<paramref name="knownFields"/>,
        /// used to allow filling in an answer that was left out, but not inventing a new field).
        /// </summary>
        public static Plan Build(
            IReadOnlyList<Requested>? requested,
            IReadOnlyDictionary<string, string?> current,
            IReadOnlyCollection<string> knownFields)
        {
            if (requested is null || requested.Count == 0)
            {
                return Fail("Send at least one change.");
            }

            if (requested.Count > MaxChanges)
            {
                return Fail($"At most {MaxChanges} answers can be corrected at once.");
            }

            var byLowerName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string field in current.Keys)
            {
                byLowerName.TryAdd(field, field);
            }

            var known = new HashSet<string>(knownFields, StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var changes = new List<Planned>();
            var unchanged = new List<string>();

            foreach (Requested item in requested)
            {
                string name = (item.Field ?? string.Empty).Trim();
                if (name.Length == 0 || name.Length > 100)
                {
                    return Fail("Each change needs a field name of up to 100 characters.");
                }

                if (string.Equals(name, ConsentField, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail("The consent answer cannot be corrected here. Consent given or withdrawn is its own record; use the consent history and the do-not-contact list.");
                }

                if (!seen.Add(name))
                {
                    return Fail($"The field \"{name}\" appears more than once.");
                }

                string? value = NormaliseValue(item.NewValue);
                if (value is not null && value.Length > MaxValueLength)
                {
                    return Fail($"An answer can be at most {MaxValueLength} characters (field \"{name}\").");
                }

                bool exists = byLowerName.TryGetValue(name, out string? stored);
                if (!exists && !known.Contains(name))
                {
                    return Fail($"\"{name}\" is not a field of this form. An answer can be changed or filled in, but a new field cannot be added.");
                }

                string canonical = exists ? stored! : known.First(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
                string? old = exists ? NormaliseValue(current[canonical]) : null;

                if (string.Equals(old, value, StringComparison.Ordinal))
                {
                    unchanged.Add(canonical);
                    continue;
                }

                changes.Add(new Planned(canonical, current.TryGetValue(canonical, out string? raw) ? raw : null, value));
            }

            return changes.Count == 0
                ? new Plan(changes, unchanged, "Nothing to change: every answer already has the value sent.")
                : new Plan(changes, unchanged, null);
        }

        private static Plan Fail(string error) => new(Array.Empty<Planned>(), Array.Empty<string>(), error);
    }
}
