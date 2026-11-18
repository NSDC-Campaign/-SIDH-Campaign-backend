namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Who a campaign targets within its follow-up series. "Responded" is measured
    /// across the WHOLE series, not just the campaign being followed up: a candidate
    /// who answered the SMS campaign's link a week after the WhatsApp campaign went
    /// out has still responded, and must not be chased again.
    /// </summary>
    public static class CampaignAudience
    {
        /// <summary>Everyone matching the campaign's states — the standalone default.</summary>
        public const string All = "All";

        /// <summary>Series members with no submission anywhere in the series.</summary>
        public const string NonResponders = "NonResponders";

        /// <summary>Series members who have submitted somewhere in the series.</summary>
        public const string Responders = "Responders";

        public static readonly string[] Modes = { All, NonResponders, Responders };

        /// <summary>Returns the canonically-cased mode, or null if unrecognised.</summary>
        public static string? Normalize(string? mode) =>
            Modes.FirstOrDefault(m => string.Equals(m, mode, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// True when the mode narrows the audience to part of the series. These modes
        /// replace the default cross-campaign hold-back: the operator has stated the
        /// rule explicitly, so the implicit one steps aside.
        /// </summary>
        public static bool IsSeriesFilter(string? mode) =>
            string.Equals(mode, NonResponders, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mode, Responders, StringComparison.OrdinalIgnoreCase);
    }
}
