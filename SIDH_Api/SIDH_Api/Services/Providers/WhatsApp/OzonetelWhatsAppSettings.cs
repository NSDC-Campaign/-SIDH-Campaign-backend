namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Ozonetel WhatsApp send API configuration (bound from the "OzonetelWhatsApp"
    /// section). Used only when the active WhatsApp provider name (or
    /// WhatsApp:Provider) is "Ozonetel". A CommunicationProvider row, when present,
    /// overrides the credentials: ApiKey → <see cref="ApiKey"/>, ApiSecret → <see cref="KookooId"/>.
    ///
    /// This is a different Ozonetel product from the CloudAgent bulk-upload API in
    /// Integrations/Ozonetel (different host, different key), hence its own section.
    /// </summary>
    public class OzonetelWhatsAppSettings
    {
        /// <summary>Send API host. Domestic India: https://in1-ccaaspro.ozonetel.com</summary>
        public string BaseUrl { get; set; } = "https://in1-ccaaspro.ozonetel.com";

        /// <summary>Template-send endpoint path.</summary>
        public string SendPath { get; set; } = "/whatsApp_API/v1/WhatsAppSendOzone/reply";

        /// <summary>Account API key, sent as the "apikey" header.</summary>
        public string ApiKey { get; set; } = string.Empty;

        /// <summary>Sender identity, e.g. "OZNTLWA:918069808457" (the WhatsApp business number registered with Ozonetel).</summary>
        public string KookooId { get; set; } = string.Empty;

        /// <summary>
        /// Public URL of the image used as the template header. Empty = no header
        /// block is sent (for templates without a media header).
        /// </summary>
        public string? HeaderImageUrl { get; set; }

        /// <summary>
        /// Zero-based index of the template's dynamic URL button, which receives the
        /// candidate's form-link code. Null = the template has no dynamic URL button.
        /// </summary>
        public int? UrlButtonIndex { get; set; } = 0;

        /// <summary>
        /// The approved template a WhatsApp campaign sends by default. Ozonetel has no
        /// template-listing API, so this is what the provider reports as its one
        /// available template and what the execute dialog preselects.
        /// </summary>
        public string DefaultTemplateName { get; set; } = string.Empty;

        /// <summary>Language of <see cref="DefaultTemplateName"/>.</summary>
        public string DefaultLanguageCode { get; set; } = "en";

        /// <summary>Prefixed to numbers not already in international form.</summary>
        public string DefaultCountryCode { get; set; } = "91";

        public int TimeoutSeconds { get; set; } = 30;
    }
}
