using SIDH_Api.Helpers;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>An outbound template message handed to a WhatsApp Business gateway.</summary>
    public sealed class WhatsAppProviderMessage
    {
        public required string MobileNumber { get; init; }

        public required string TemplateName { get; init; }

        public string LanguageCode { get; init; } = "en";

        public IReadOnlyList<string> Parameters { get; init; } = Array.Empty<string>();

        public string? ReferenceId { get; init; }

        public string? Token { get; init; }

        /// <summary>
        /// The candidate's encoded form-link code (as minted by IFormLinkProtector),
        /// for templates whose URL button takes a dynamic suffix: the provider sends
        /// this value and the approved template supplies the https://…/form/ prefix.
        /// Null when the recipient has no link; providers without URL buttons ignore it.
        /// </summary>
        public string? FormLinkCode { get; init; }

        /// <summary>
        /// Our own tracking value for this send attempt (see <see cref="WhatsAppCallbackData"/>). Providers that return a
        /// caller value on their status callbacks send it, so a callback can be matched to the log row even when it does
        /// not carry the id the send returned. Null when there is none.
        /// </summary>
        public string? CallbackData { get; init; }

        /// <summary>
        /// The candidate's approved template variables (CandidateName, State, FormLink, ...), for providers that build
        /// the body values from configuration when <see cref="Parameters"/> is empty. Null when not available.
        /// </summary>
        public IReadOnlyDictionary<string, string?>? Variables { get; init; }
    }

    /// <summary>The outcome of a provider send attempt.</summary>
    public sealed class WhatsAppProviderResult
    {
        public bool Success { get; init; }

        public string? ProviderMessageId { get; init; }

        public string Status { get; init; } = WhatsAppStatus.Pending;

        public string? ErrorMessage { get; init; }

        /// <summary>
        /// True when the provider refused for a reason every following message would hit too (key, account, template,
        /// rate limit). Campaign runs and bulk retries stop when they see it instead of failing everyone one by one.
        /// </summary>
        public bool StopSending { get; init; }

        public static WhatsAppProviderResult Accepted(string messageId) => new()
        {
            Success = true,
            ProviderMessageId = messageId,
            Status = WhatsAppStatus.Sent,
        };

        public static WhatsAppProviderResult Rejected(string error) => new()
        {
            Success = false,
            Status = WhatsAppStatus.Failed,
            ErrorMessage = error,
        };

        /// <summary>Refused, and sending should stop (see <see cref="StopSending"/>).</summary>
        public static WhatsAppProviderResult Halted(string error) => new()
        {
            Success = false,
            Status = WhatsAppStatus.Failed,
            ErrorMessage = error,
            StopSending = true,
        };
    }

    /// <summary>What a provider says about one template in one language before a run.</summary>
    public enum WhatsAppTemplateCheckOutcome
    {
        /// <summary>The provider cannot check templates; the run goes ahead as before.</summary>
        NotChecked,

        Approved,

        /// <summary>Not found, or found but not approved (pending, rejected, paused, disabled).</summary>
        NotApproved,

        /// <summary>The check itself failed for a reason that would stop every send too (key, account, provider down).</summary>
        Halt,
    }

    public sealed record WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome Outcome, string? Detail = null)
    {
        public static readonly WhatsAppTemplateCheck NotChecked = new(WhatsAppTemplateCheckOutcome.NotChecked);
    }

    /// <summary>A provider's view of a previously submitted message.</summary>
    public sealed class WhatsAppProviderStatusResult
    {
        public string Status { get; init; } = WhatsAppStatus.Pending;

        public DateTime? DeliveredDate { get; init; }

        public DateTime? ReadDate { get; init; }

        public string? ErrorMessage { get; init; }
    }

    /// <summary>An approved WhatsApp message template as reported by the provider.</summary>
    public sealed class WhatsAppTemplateInfo
    {
        public required string Name { get; init; }

        public string LanguageCode { get; init; } = "en";

        public string? Category { get; init; }

        public string? Body { get; init; }

        public int ParameterCount { get; init; }
    }

    /// <summary>A new WhatsApp template to submit to the provider for approval.</summary>
    public sealed class WhatsAppTemplateDraft
    {
        public required string Name { get; init; }

        public string LanguageCode { get; init; } = "en";

        /// <summary>WhatsApp category: MARKETING, UTILITY or AUTHENTICATION.</summary>
        public string Category { get; init; } = "UTILITY";

        /// <summary>Body text, with {{1}}, {{2}}, … placeholders for parameters.</summary>
        public required string Body { get; init; }

        /// <summary>Header component type. Defaults to None (no header component at all).</summary>
        public WhatsAppHeaderType HeaderType { get; init; } = WhatsAppHeaderType.None;

        /// <summary>Header text (no variables) when <see cref="HeaderType"/> is Text.</summary>
        public string? Header { get; init; }

        /// <summary>Media kind ("IMAGE", "VIDEO" or "DOCUMENT") when <see cref="HeaderType"/> is Media.</summary>
        public string? HeaderMediaFormat { get; init; }

        /// <summary>
        /// Meta media handle for the sample asset, obtained via the Resumable Upload
        /// API, required when <see cref="HeaderType"/> is Media.
        /// </summary>
        public string? HeaderMediaHandle { get; init; }

        /// <summary>Optional footer text.</summary>
        public string? Footer { get; init; }

        /// <summary>Sample values for the body placeholders, used by the provider's review.</summary>
        public IReadOnlyList<string> Example { get; init; } = Array.Empty<string>();

        /// <summary>
        /// Template buttons, in the exact order they'll be submitted. Meta requires
        /// same-type buttons to stay contiguous (all quick-replies together, all
        /// call-to-action buttons together) — <see cref="WhatsAppService"/> validates
        /// this before a draft ever reaches a provider.
        /// </summary>
        public IReadOnlyList<WhatsAppTemplateButton> Buttons { get; init; } = Array.Empty<WhatsAppTemplateButton>();
    }

    /// <summary>Header component type, matching Meta's template editor.</summary>
    public enum WhatsAppHeaderType
    {
        None,
        Text,
        Media,
        Location,
    }

    /// <summary>Button type, matching Meta's template component vocabulary.</summary>
    public enum WhatsAppButtonType
    {
        /// <summary>Text-only; tapping it messages back the exact label. Max 10 per template.</summary>
        QuickReply,

        /// <summary>Dials a fixed phone number. Max 1 per template.</summary>
        PhoneNumber,

        /// <summary>Opens a (optionally dynamic) URL. Max 2 per template.</summary>
        Url,
    }

    /// <summary>One template button. Only the fields relevant to <see cref="Type"/> are used.</summary>
    public sealed class WhatsAppTemplateButton
    {
        public required WhatsAppButtonType Type { get; init; }

        /// <summary>Button label, shown on the button (max 25 characters).</summary>
        public required string Text { get; init; }

        /// <summary>Required when <see cref="Type"/> is <see cref="WhatsAppButtonType.PhoneNumber"/> (E.164).</summary>
        public string? PhoneNumber { get; init; }

        /// <summary>Required when <see cref="Type"/> is <see cref="WhatsAppButtonType.Url"/>.</summary>
        public string? Url { get; init; }
    }

    /// <summary>The outcome of a template-creation request.</summary>
    public sealed class WhatsAppTemplateCreateResult
    {
        public bool Success { get; init; }

        /// <summary>Template name (echoed back) once accepted.</summary>
        public string? Name { get; init; }

        /// <summary>Provider-assigned template id, when returned.</summary>
        public string? TemplateId { get; init; }

        /// <summary>Review status, e.g. "PENDING", "APPROVED", "REJECTED".</summary>
        public string? Status { get; init; }

        public string? ErrorMessage { get; init; }

        public static WhatsAppTemplateCreateResult Accepted(string name, string? templateId, string? status) => new()
        {
            Success = true,
            Name = name,
            TemplateId = templateId,
            Status = string.IsNullOrWhiteSpace(status) ? "PENDING" : status,
        };

        public static WhatsAppTemplateCreateResult Rejected(string error) => new()
        {
            Success = false,
            ErrorMessage = error,
        };
    }
}
