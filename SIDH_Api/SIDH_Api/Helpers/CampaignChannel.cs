namespace SIDH_Api.Helpers
{
    /// <summary>Supported campaign channels and validation/normalisation helpers.</summary>
    public static class CampaignChannel
    {
        public const string Sms = "SMS";
        public const string WhatsApp = "WhatsApp";
        public const string AgentAssisted = "AgentAssisted";
        public const string Ivrs = "IVRS";
        public const string Form = "Form";

        public static readonly string[] All = { Sms, WhatsApp, AgentAssisted, Ivrs, Form };

        /// <summary>
        /// Channels a new campaign may be created on. IVRS and Form remain in
        /// <see cref="All"/> so campaigns created before this narrowing keep
        /// displaying, filtering and editing correctly — they just can no longer
        /// be chosen for new work.
        /// </summary>
        public static readonly string[] Selectable = { Sms, WhatsApp, AgentAssisted };

        public static bool IsValid(string? channel) =>
            channel is not null && All.Contains(channel, StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns the canonically-cased channel if it can be chosen for a new campaign, else null.</summary>
        public static string? NormalizeSelectable(string? channel) =>
            Selectable.FirstOrDefault(c => string.Equals(c, channel, StringComparison.OrdinalIgnoreCase));

        /// <summary>Returns the canonically-cased channel, or null if unrecognised.</summary>
        public static string? Normalize(string? channel) =>
            All.FirstOrDefault(c => string.Equals(c, channel, StringComparison.OrdinalIgnoreCase));
    }
}
