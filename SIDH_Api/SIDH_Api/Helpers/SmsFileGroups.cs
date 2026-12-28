namespace SIDH_Api.Helpers
{
    /// <summary>The people of one state who get one language, counted.</summary>
    /// <param name="State">The state's name; empty when it is not known.</param>
    public sealed record SmsStateCount(string Language, string State, int People);

    /// <summary>People who share files: one big state, or the small states of one language together.</summary>
    /// <param name="States">Smallest first, the order they are written to the file in.</param>
    public sealed record SmsFileGroup(string Language, IReadOnlyList<SmsStateCount> States)
    {
        public int People => States.Sum(s => s.People);

        /// <summary>About how many files; a file may also be cut short by its size.</summary>
        public int Files(int peoplePerFile) => (int)Math.Ceiling(People / (double)Math.Max(1, peoplePerFile));
    }

    /// <summary>
    /// The order an SMS campaign's files go out in. Every file is a campaign on the Tata Tele portal, which runs only a few
    /// at a time, so small states do not get one each: those of one language go together, first. Each big state then gets
    /// its own files, smallest state first. The send window's plan and the send itself both use this, so they agree.
    /// </summary>
    public static class SmsFileGroups
    {
        /// <param name="smallState">A state with fewer people than this (in one language) is a small one.</param>
        public static List<SmsFileGroup> Order(IEnumerable<SmsStateCount> counts, int smallState)
        {
            List<SmsStateCount> all = counts.Where(c => c.People > 0)
                .OrderBy(c => c.People).ThenBy(c => c.State, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Language, StringComparer.Ordinal)
                .ToList();

            IEnumerable<SmsFileGroup> together = all.Where(c => c.People < smallState)
                .GroupBy(c => c.Language)
                .Select(g => new SmsFileGroup(g.Key, g.ToList()))
                .OrderBy(g => g.People).ThenBy(g => g.Language, StringComparer.Ordinal);
            IEnumerable<SmsFileGroup> alone = all.Where(c => c.People >= smallState)
                .Select(c => new SmsFileGroup(c.Language, new[] { c }));
            return together.Concat(alone).ToList();
        }

        /// <summary>One spelling per state, so "GOA" and "Goa " count as one.</summary>
        public static string StateKey(string? state) => (state ?? string.Empty).Trim().ToUpperInvariant();
    }
}
