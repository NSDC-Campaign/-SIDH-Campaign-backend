namespace SIDH_Api.Services.Providers.Msg91
{
    /// <summary>
    /// MSG91 credentials and endpoint configuration (bound from the "Msg91"
    /// configuration section). One AuthKey backs both the SMS and WhatsApp APIs;
    /// the channel-specific sub-sections carry the sender/flow/number details.
    /// Endpoint paths are configurable so MSG91 API revisions can be absorbed
    /// without a code change.
    /// </summary>
    public class Msg91Settings
    {
        /// <summary>MSG91 account AuthKey, sent as the <c>authkey</c> header on every call.</summary>
        public string? AuthKey { get; set; }

        /// <summary>Base URL for the MSG91 control API.</summary>
        public string BaseUrl { get; set; } = "https://control.msg91.com";

        /// <summary>
        /// Optional country code (e.g. "91") prepended to recipient numbers that are
        /// not already in international form. MSG91 expects numbers with the country
        /// code and no leading '+', so this normalises national-format numbers.
        /// </summary>
        public string? DefaultCountryCode { get; set; }

        /// <summary>
        /// Optional shared secret. When set, inbound delivery-report webhooks must
        /// present it (as the <c>token</c> query value or <c>X-Webhook-Token</c>
        /// header) or they are rejected. Leave empty to accept unauthenticated
        /// callbacks (development only).
        /// </summary>
        public string? WebhookSecret { get; set; }

        /// <summary>SMS channel settings.</summary>
        public Msg91SmsSettings Sms { get; set; } = new();

        /// <summary>WhatsApp channel settings.</summary>
        public Msg91WhatsAppSettings WhatsApp { get; set; } = new();
    }

    /// <summary>MSG91 SMS (Flow API v5) settings.</summary>
    public class Msg91SmsSettings
    {
        /// <summary>
        /// DLT-approved Flow / template id used to deliver messages. The message
        /// body is passed as a flow variable (see <see cref="BodyVariable"/>).
        /// </summary>
        public string? TemplateId { get; set; }

        /// <summary>Registered DLT sender / header id (optional; usually baked into the flow).</summary>
        public string? SenderId { get; set; }

        /// <summary>Flow variable name that carries the message body (default "body").</summary>
        public string BodyVariable { get; set; } = "body";

        /// <summary>Relative path of the MSG91 flow (send) endpoint.</summary>
        public string SendPath { get; set; } = "/api/v5/flow/";

        /// <summary>Relative path of the MSG91 add-template endpoint.</summary>
        public string AddTemplatePath { get; set; } = "/api/v5/sms/addTemplate";
    }

    /// <summary>MSG91 WhatsApp (Business API) settings.</summary>
    public class Msg91WhatsAppSettings
    {
        /// <summary>
        /// Base URL for the WhatsApp API. MSG91 documents WhatsApp on api.msg91.com
        /// (SMS uses control.msg91.com); leave empty to fall back to the shared BaseUrl.
        /// </summary>
        public string? BaseUrl { get; set; } = "https://api.msg91.com";

        /// <summary>The WhatsApp integrated (business) number registered with MSG91.</summary>
        public string? IntegratedNumber { get; set; }

        /// <summary>Optional WhatsApp template namespace (WABA), included in the send payload when set.</summary>
        public string? Namespace { get; set; }

        /// <summary>Relative path of the outbound-message (send template) endpoint.</summary>
        public string SendPath { get; set; } = "/api/v5/whatsapp/whatsapp-outbound-message/bulk/";

        /// <summary>Relative path of the get-templates endpoint (integrated number appended).</summary>
        public string TemplatesPath { get; set; } = "/api/v5/whatsapp/get-template-details/";

        /// <summary>Relative path of the create-template endpoint (integrated number appended).</summary>
        public string CreateTemplatePath { get; set; } = "/api/v5/whatsapp/create-template/";
    }
}
