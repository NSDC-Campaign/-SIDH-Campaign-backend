namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Tata Tele Business Omni WhatsApp API (bound from the "TataWhatsApp" section). Secrets come from App Service
    /// settings (Key Vault references): TataWhatsApp__ApiKey and TataWhatsApp__WebhookSecret. Never appsettings.json.
    /// </summary>
    public class TataWhatsAppSettings
    {
        public string BaseUrl { get; set; } = "https://wb.omni.tatatelebusiness.com";

        public string SendPath { get; set; } = "/whatsapp-cloud/messages";

        /// <summary>Template status lookup (GET, by name and language).</summary>
        public string TemplateStatusPath { get; set; } = "/templates/template";

        /// <summary>Access token from the Omni panel: Settings, Channels, WhatsApp.</summary>
        public string? ApiKey { get; set; }

        /// <summary>Shared secret Tata sends back on the webhook (X-Webhook-Token header, or ?token= when headers are not possible).</summary>
        public string? WebhookSecret { get; set; }

        /// <summary>Label sent as "source" with every message.</summary>
        public string? Source { get; set; } = "SIDH";

        public string DefaultCountryCode { get; set; } = "91";

        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>
        /// The approved template a campaign sends. The campaign screen does not ask for one, so this is the template
        /// every WhatsApp run uses. Same name in every language.
        /// </summary>
        public string? DefaultTemplateName { get; set; }

        /// <summary>
        /// The template's body values, in order ({{1}}, {{2}}, ...), written with our variables, for example
        /// ["{{CandidateName}}"]. Filled per candidate. Empty when the body has no variables.
        /// </summary>
        public string[] BodyParameters { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Index of the template's dynamic URL button that carries the candidate's form link (the button URL in the
        /// template is "{App:PublicBaseUrl}/form/{{1}}"). Null when the template has no such button.
        /// </summary>
        public int? UrlButtonIndex { get; set; } = 0;

        /// <summary>
        /// Our language codes (States table) to the code the template was registered with in Tata, where they differ,
        /// for example "en" to "en_US". Codes not listed are sent as they are.
        /// </summary>
        public Dictionary<string, string> LanguageCodes { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Ask Tata, before a run, which languages the template is approved in. Turn off only if the lookup misbehaves.</summary>
        public bool CheckTemplateBeforeRun { get; set; } = true;

        /// <summary>
        /// Replies that mean "stop messaging me" (whole message, case and punctuation ignored). A candidate who sends one
        /// is put on the WhatsApp do-not-contact list.
        /// </summary>
        public string[] OptOutKeywords { get; set; } = { "STOP", "STOP ALL", "UNSUBSCRIBE", "OPT OUT", "OPTOUT" };
    }
}
