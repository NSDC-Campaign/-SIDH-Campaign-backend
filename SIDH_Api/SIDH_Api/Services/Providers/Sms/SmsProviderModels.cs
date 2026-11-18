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
        /// Optional per-template MSG91/DLT flow id to send through. When set it takes
        /// precedence over the provider's globally configured flow id, so each
        /// registered template sends through its own flow (dynamic templates).
        /// </summary>
        public string? TemplateId { get; init; }
    }

    /// <summary>The outcome of a provider send attempt.</summary>
    public sealed class SmsProviderResult
    {
        public bool Success { get; init; }

        public string? ProviderMessageId { get; init; }

        public string Status { get; init; } = SmsStatus.Pending;

        public string? ErrorMessage { get; init; }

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
    }

    /// <summary>A provider's view of a previously submitted message.</summary>
    public sealed class SmsProviderStatusResult
    {
        public string Status { get; init; } = SmsStatus.Pending;

        public DateTime? DeliveredDate { get; init; }

        public string? ErrorMessage { get; init; }
    }

    /// <summary>A new SMS/DLT template to register with the provider.</summary>
    public sealed class SmsProviderTemplateDraft
    {
        public required string Name { get; init; }

        /// <summary>DLT-approved SMS content, with the provider's variable markers.</summary>
        public required string Content { get; init; }

        /// <summary>Registered DLT sender / header id.</summary>
        public string? SenderId { get; init; }

        /// <summary>DLT-approved template id from the operator's DLT portal.</summary>
        public string? DltTemplateId { get; init; }
    }

    /// <summary>The outcome of registering a template with the provider.</summary>
    public sealed class SmsProviderTemplateResult
    {
        public bool Success { get; init; }

        /// <summary>Provider template (flow) id used when sending.</summary>
        public string? TemplateId { get; init; }

        /// <summary>Review status, e.g. "PENDING", "APPROVED".</summary>
        public string? Status { get; init; }

        public string? ErrorMessage { get; init; }

        public static SmsProviderTemplateResult Accepted(string templateId, string? status) => new()
        {
            Success = true,
            TemplateId = templateId,
            Status = string.IsNullOrWhiteSpace(status) ? "PENDING" : status,
        };

        public static SmsProviderTemplateResult Rejected(string error) => new()
        {
            Success = false,
            ErrorMessage = error,
        };
    }
}
