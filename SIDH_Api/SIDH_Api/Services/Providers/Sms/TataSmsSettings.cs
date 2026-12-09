namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Tata Tele Business Omni SMS API (bound from the "TataSms" section). Secrets are never kept in the repository:
    /// set them as App Service settings, normally as Key Vault references (TataSms__ApiKey, TataSms__WebhookSecret).
    /// Selected when Sms:Provider (or the active SMS CommunicationProvider row) is "TataTele".
    /// </summary>
    public class TataSmsSettings
    {
        public string BaseUrl { get; set; } = "https://api.omni.tatatelebusiness.com";

        public string SendPath { get; set; } = "/public/sms/messages";

        /// <summary>API key from the SMS card in the Tata Omni portal (Account Settings, API Keys). Sent in the Authorization header.</summary>
        public string? ApiKey { get; set; }

        /// <summary>
        /// Shared secret for the delivery webhook. Add it in the Tata Omni portal as a custom header named X-Webhook-Token on
        /// the SMS webhook. With no secret configured every webhook call is refused.
        /// </summary>
        public string? WebhookSecret { get; set; }

        /// <summary>Label Tata shows as the source of the message (at most 50 characters).</summary>
        public string Source { get; set; } = "SIDH";

        /// <summary>Country code added to numbers that do not already carry one.</summary>
        public string DefaultCountryCode { get; set; } = "91";

        public int TimeoutSeconds { get; set; } = 30;
    }
}
