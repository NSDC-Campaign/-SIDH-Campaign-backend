namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The channels a do-not-contact request can cover. "Voice" stands for agent-assisted calls and IVRS,
    /// "All" for every channel. A request for All blocks every channel; one for a single channel blocks
    /// only that.
    /// </summary>
    public static class SuppressionChannel
    {
        public const string All = "All";
        public const string Sms = "SMS";
        public const string WhatsApp = "WhatsApp";
        public const string Voice = "Voice";

        public static readonly string[] Values = { All, Sms, WhatsApp, Voice };

        /// <summary>The suppression channel that governs a campaign channel. Unknown channels fall back to All only.</summary>
        public static string ForCampaign(string? campaignChannel) => campaignChannel switch
        {
            _ when Eq(campaignChannel, CampaignChannel.Sms) => Sms,
            _ when Eq(campaignChannel, CampaignChannel.WhatsApp) => WhatsApp,
            _ when Eq(campaignChannel, CampaignChannel.AgentAssisted) => Voice,
            _ when Eq(campaignChannel, CampaignChannel.Ivrs) => Voice,
            _ => All,
        };

        /// <summary>Canonical spelling of a channel, or null when it is not one of <see cref="Values"/>.</summary>
        public static string? Normalise(string? value) =>
            Values.FirstOrDefault(v => string.Equals(v, value?.Trim(), StringComparison.OrdinalIgnoreCase));

        private static bool Eq(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    }

    public static class SuppressionReason
    {
        public const string CandidateRequest = "CandidateRequest";
        public const string StaffRecorded = "StaffRecorded";
        public const string ClientInstruction = "ClientInstruction";
        public const string Other = "Other";

        public static readonly string[] Values = { CandidateRequest, StaffRecorded, ClientInstruction, Other };

        public static string? Normalise(string? value) =>
            Values.FirstOrDefault(v => string.Equals(v, value?.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
