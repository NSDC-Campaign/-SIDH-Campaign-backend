using SIDH_Api.DTOs.Common;
using SIDH_Api.DTOs.FormResponses;

namespace SIDH_Api.Helpers
{
    /// <summary>One answer to one question and how many submissions carried it, as counted by the database.</summary>
    public sealed record AnswerCount(string Field, string Value, int Count);

    /// <summary>
    /// Turns the counted answers into the "Breakdown by question" view. A question answered by typing has nearly as many
    /// different answers as people, so only its most common ones are sent with the page; the rest are paged through
    /// with <see cref="Find"/>. Phone numbers and emails typed into an answer are hidden in both.
    /// </summary>
    public static class AnswerBreakdown
    {
        /// <summary>Answers shown on the page for a typed question.</summary>
        public const int TopTyped = 5;

        /// <summary>
        /// A question that is no longer in the form's file (an older version asked it) counts as typed when it has more
        /// different answers than this: no set of choices on these forms is that long.
        /// </summary>
        public const int MostChoices = 12;

        public static List<FieldBreakdown> Build(IEnumerable<AnswerCount> answers, IReadOnlyList<FormQuestion> questions)
        {
            var asked = new Dictionary<string, (int Order, bool Typed)>(StringComparer.OrdinalIgnoreCase);
            foreach (FormQuestion question in questions)
            {
                asked.TryAdd(question.Field, (asked.Count, question.Typed));
            }

            return answers
                .GroupBy(a => a.Field, StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    List<FieldValueCount> values = Merge(g);
                    bool typed = asked.TryGetValue(g.Key, out var question) ? question.Typed : values.Count > MostChoices;
                    return new
                    {
                        Order = asked.ContainsKey(g.Key) ? question.Order : int.MaxValue,
                        Breakdown = new FieldBreakdown
                        {
                            Field = g.Key,
                            Typed = typed,
                            Answers = values.Sum(v => v.Count),
                            Distinct = values.Count,
                            Values = typed ? values.Take(TopTyped).ToList() : values,
                        },
                    };
                })
                .OrderBy(x => x.Order)
                .ThenBy(x => x.Breakdown.Field, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Breakdown)
                .ToList();
        }

        /// <summary>
        /// One page of a question's answers, most common first. The search runs on the text as shown, so typing part of
        /// a phone number cannot find the hidden one.
        /// </summary>
        public static PagedResult<FieldValueCount> Find(IEnumerable<AnswerCount> answers, string? find, int page, int pageSize)
        {
            List<FieldValueCount> values = Merge(answers);
            if (!string.IsNullOrWhiteSpace(find))
            {
                string term = find.Trim();
                values = values.Where(v => v.Value.Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
            }

            long skip = (long)(page - 1) * pageSize;
            List<FieldValueCount> items = skip >= values.Count ? new() : values.Skip((int)skip).Take(pageSize).ToList();
            return new PagedResult<FieldValueCount>(items, page, pageSize, values.Count);
        }

        // Answers that read the same once contacts are hidden, or that differ only in spacing at the ends, are one answer.
        private static List<FieldValueCount> Merge(IEnumerable<AnswerCount> answers) => answers
            .Where(a => !string.IsNullOrWhiteSpace(a.Value))
            .GroupBy(a => PiiMasking.HideContacts(a.Value)!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => new FieldValueCount { Value = g.Key, Count = g.Sum(a => a.Count) })
            .OrderByDescending(v => v.Count)
            .ThenBy(v => v.Value, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
