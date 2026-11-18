namespace SIDH_Api.Helpers
{
    /// <summary>
    /// How a form interaction ended. Clause 7 of the agreement lets two questions
    /// close the record early — Q1 when the person on the line is not the candidate,
    /// Q2 when they deny completing the training — and those interactions must be
    /// distinguishable from a survey answered in full, or a wrong number counts as
    /// a respondent in every response-rate figure.
    ///
    /// Codes are validated here rather than by a database CHECK constraint: clause 7
    /// allows the instrument to gain new outcomes through the formal Change Request
    /// process, and a constraint would make each one a schema migration.
    /// </summary>
    public static class ResponseDisposition
    {
        /// <summary>The survey was answered through to the end. The default.</summary>
        public const string Completed = "Completed";

        /// <summary>Clause 7 Q1 answered No — the person reached is not the candidate.</summary>
        public const string WrongContact = "WrongContact";

        /// <summary>Clause 7 Q2 answered No — the candidate denies completing the training.</summary>
        public const string TrainingNotConfirmed = "TrainingNotConfirmed";

        public static readonly string[] All = { Completed, WrongContact, TrainingNotConfirmed };

        /// <summary>
        /// Outcomes that closed the interaction before the survey was answered.
        /// Reporting counts these as contacted-and-closed, never as responded.
        /// </summary>
        public static readonly string[] Terminal = { WrongContact, TrainingNotConfirmed };

        /// <summary>
        /// Returns the canonically-cased code, or null if unrecognised. A submission
        /// carrying an unknown code is stored as <see cref="Completed"/> rather than
        /// rejected — the candidate's answers are worth more than the label on them.
        /// </summary>
        public static string? Normalize(string? disposition) =>
            All.FirstOrDefault(d => string.Equals(d, disposition, StringComparison.OrdinalIgnoreCase));

        /// <summary>True when the interaction ended before the survey was answered.</summary>
        public static bool IsTerminal(string? disposition) =>
            Terminal.Contains(disposition, StringComparer.OrdinalIgnoreCase);
    }
}
