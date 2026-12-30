using SIDH_Api.Helpers;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>An outbound SMS handed to a provider gateway.</summary>
    public sealed class SmsProviderMessage
    {
        public required string MobileNumber { get; init; }

        public required string Message { get; init; }

        public string? ReferenceId { get; init; }

        public string? Token { get; init; }

        /// <summary>
        /// For gateways that send only pre-approved templates by name (Tata Tele): the provider's template name for the
        /// language this message is in. Null when the campaign template has no name set for that language.
        /// </summary>
        public string? ProviderTemplateName { get; init; }

        /// <summary>
        /// The template's variable values in the order the variables appear in the template text, so the first value
        /// fills {{1}} of the DLT template, the second {{2}}, and so on. Null when the message has no campaign template.
        /// </summary>
        public IReadOnlyList<string>? TemplateValues { get; init; }

        /// <summary>The template's own text with its {{variables}}, for gateways that take the text and values apart (Tata Tele by file).</summary>
        public string? TemplateText { get; init; }

        /// <summary>DLT template ID of the language this message is in.</summary>
        public string? DltTemplateId { get; init; }

        /// <summary>Language of the template variant used (for error messages only).</summary>
        public string? Language { get; init; }
    }

    /// <summary>The outcome of a provider send attempt.</summary>
    public sealed class SmsProviderResult
    {
        public bool Success { get; init; }

        public string? ProviderMessageId { get; init; }

        public string Status { get; init; } = SmsStatus.Pending;

        public string? ErrorMessage { get; init; }

        /// <summary>
        /// True when the failure is not about this one message but about the account, the key or the template (an expired
        /// key, no credit, an inactive template): every following message would fail the same way, so a bulk send or a
        /// campaign run stops instead of failing each remaining candidate one by one.
        /// </summary>
        public bool StopSending { get; init; }

        /// <summary>
        /// True when no clear answer came back, so the message may have been sent. It is not marked as failed: a retry
        /// could send it twice.
        /// </summary>
        public bool MayHaveBeenSent { get; init; }

        public static SmsProviderResult Uncertain(string error) => new()
        {
            Success = false,
            Status = SmsStatus.Pending,
            ErrorMessage = error,
            MayHaveBeenSent = true,
        };

        public static SmsProviderResult Accepted(string messageId) => new()
        {
            Success = true,
            ProviderMessageId = messageId,
            Status = SmsStatus.Sent,
        };

        public static SmsProviderResult Rejected(string error) => new()
        {
            Success = false,
            Status = SmsStatus.Failed,
            ErrorMessage = error,
        };

        /// <summary>A failure that every following message would hit too; see <see cref="StopSending"/>.</summary>
        public static SmsProviderResult Halted(string error) => new()
        {
            Success = false,
            Status = SmsStatus.Failed,
            ErrorMessage = error,
            StopSending = true,
        };
    }

    /// <summary>A provider's view of a previously submitted message.</summary>
    public sealed class SmsProviderStatusResult
    {
        public string Status { get; init; } = SmsStatus.Pending;

        public DateTime? DeliveredDate { get; init; }

        public string? ErrorMessage { get; init; }
    }
}
