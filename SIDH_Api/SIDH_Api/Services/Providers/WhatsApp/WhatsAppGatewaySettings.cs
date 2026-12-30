namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>WhatsApp gateway selection (bound from the "WhatsApp" configuration section).</summary>
    public class WhatsAppGatewaySettings
    {
        /// <summary>
        /// Provider used when no active WhatsApp CommunicationProvider row exists in
        /// the database — e.g. "TataTele", "Meta" or "Default" (the simulator).
        /// </summary>
        public string Provider { get; set; } = DefaultWhatsAppProvider.ProviderName;
    }
}
