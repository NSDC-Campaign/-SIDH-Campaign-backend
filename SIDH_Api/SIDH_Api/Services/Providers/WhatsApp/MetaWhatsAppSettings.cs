namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Meta WhatsApp Cloud API credentials (bound from the "MetaWhatsApp"
    /// configuration section). Used only when the active provider name (or
    /// WhatsApp:Provider) is "Meta". A CommunicationProvider row, when present,
    /// overrides these: ApiKey → AccessToken, ApiSecret → PhoneNumberId,
    /// BaseUrl → BusinessAccountId.
    /// </summary>
    public class MetaWhatsAppSettings
    {
        /// <summary>Graph API host.</summary>
        public string BaseUrl { get; set; } = "https://graph.facebook.com";

        /// <summary>Graph API version segment, e.g. "v21.0".</summary>
        public string ApiVersion { get; set; } = "v21.0";

        /// <summary>Permanent (or temporary test) access token from the Meta app.</summary>
        public string AccessToken { get; set; } = string.Empty;

        /// <summary>The "Phone number ID" of the sending number (NOT the phone number itself).</summary>
        public string PhoneNumberId { get; set; } = string.Empty;

        /// <summary>WhatsApp Business Account (WABA) id — needed for listing/creating templates.</summary>
        public string BusinessAccountId { get; set; } = string.Empty;

        /// <summary>Prefixed to numbers not already in international form.</summary>
        public string DefaultCountryCode { get; set; } = "91";

        /// <summary>
        /// Shared secret used only for the webhook verification handshake (Meta App →
        /// WhatsApp → Configuration → Webhook). Set this to any string of your choosing
        /// and register the SAME value there as the "Verify token" — Meta echoes it
        /// back on the one-time GET subscription request to prove you own the endpoint.
        /// </summary>
        public string? VerifyToken { get; set; }

        /// <summary>
        /// The Meta app's "App secret" (App settings → Basic). Meta signs every webhook
        /// POST with it (<c>X-Hub-Signature-256</c>); the status endpoint refuses any
        /// call whose signature does not match. Required for the webhook to accept
        /// anything — with no secret configured every POST is rejected. Set it as the
        /// App Service setting <c>MetaWhatsApp__AppSecret</c>, never in source.
        /// </summary>
        public string? AppSecret { get; set; }
    }
}
