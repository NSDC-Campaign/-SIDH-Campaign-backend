namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Twilio SMS credentials (bound from the "Twilio" configuration section).
    /// Used only when the active provider name (or Sms:Provider) is "Twilio".
    /// A CommunicationProvider row, when present, overrides these:
    /// ApiKey → AccountSid, ApiSecret → AuthToken, BaseUrl → From number.
    /// </summary>
    public class TwilioSettings
    {
        public string AccountSid { get; set; } = string.Empty;

        public string AuthToken { get; set; } = string.Empty;

        /// <summary>Twilio phone number to send from (E.164, e.g. +14155551234). Ignored if MessagingServiceSid is set.</summary>
        public string FromNumber { get; set; } = string.Empty;

        /// <summary>Optional Messaging Service SID (preferred over FromNumber when set).</summary>
        public string MessagingServiceSid { get; set; } = string.Empty;

        /// <summary>Prefixed to numbers not already in international form (e.g. +91).</summary>
        public string DefaultCountryCode { get; set; } = "+91";
    }
}
