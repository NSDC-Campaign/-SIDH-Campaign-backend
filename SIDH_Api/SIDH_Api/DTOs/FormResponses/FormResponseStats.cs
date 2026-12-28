namespace SIDH_Api.DTOs.FormResponses
{
    /// <summary>A single value of a field and how many matching submissions carried it.</summary>
    public class FieldValueCount
    {
        public string Value { get; set; } = string.Empty;

        public int Count { get; set; }
    }

    /// <summary>Distribution of one field's values across the matching submissions.</summary>
    public class FieldBreakdown
    {
        public string Field { get; set; } = string.Empty;

        /// <summary>The candidate types the answer, rather than choosing it from a list.</summary>
        public bool Typed { get; set; }

        /// <summary>How many answers were given to this question, over all its values.</summary>
        public int Answers { get; set; }

        /// <summary>How many different answers were given.</summary>
        public int Distinct { get; set; }

        /// <summary>Every value of a choice question; only the most common ones of a typed question.</summary>
        public List<FieldValueCount> Values { get; set; } = new();
    }

    /// <summary>
    /// Completion dashboard for a form: how many recipients were sent the link,
    /// how many submitted, and — for the current filters — a per-field breakdown.
    /// </summary>
    public class FormResponseStats
    {
        public int FormId { get; set; }

        /// <summary>Recipients who were sent this form's link (campaign-scoped).</summary>
        public int Sent { get; set; }

        /// <summary>
        /// Surveys answered in full (campaign/date scoped, before field filters).
        /// Interactions that closed early are counted in <see cref="Closed"/>.
        /// </summary>
        public int Submitted { get; set; }

        /// <summary>
        /// Interactions that reached the candidate but ended before the survey was
        /// answered — wrong number, training not confirmed (agreement clause 7).
        /// </summary>
        public int Closed { get; set; }

        /// <summary>Closed interactions broken down by disposition code.</summary>
        public List<FieldValueCount> ClosedByDisposition { get; set; } = new();

        /// <summary>Submissions matching the current field filters + search.</summary>
        public int Matching { get; set; }

        /// <summary>Submitted / Sent as a 0–1 fraction (0 when nothing was sent).</summary>
        public double CompletionRate { get; set; }

        /// <summary>Per-field value distribution over the matching set (drives charts).</summary>
        public List<FieldBreakdown> Fields { get; set; } = new();

        /// <summary>
        /// Matching submissions the candidates filled themselves, by device (Android, iPhone / iPad, Keypad phone,
        /// Computer, Unknown). Agent-filled forms are left out.
        /// </summary>
        public List<FieldValueCount> SubmittedByDevice { get; set; } = new();

        /// <summary>
        /// Candidates who opened this form's link, by device (campaign and date scoped; answer filters cannot apply,
        /// as an open has no answers). Includes phones whose browser could not run the form.
        /// </summary>
        public List<FieldValueCount> OpenedByDevice { get; set; } = new();
    }
}
