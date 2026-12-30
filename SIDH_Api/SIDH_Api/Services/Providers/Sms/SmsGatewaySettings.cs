namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>SMS gateway selection (bound from the "Sms" configuration section).</summary>
    public class SmsGatewaySettings
    {
        /// <summary>
        /// Provider used when no active SMS CommunicationProvider row exists in the
        /// database — e.g. "TataBulk" or "Default" (the simulator).
        /// </summary>
        public string Provider { get; set; } = DefaultSmsProvider.ProviderName;
    }
}
