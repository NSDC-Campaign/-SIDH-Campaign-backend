namespace SIDH_Api.DTOs.Webhooks
{
    /// <summary>
    /// A provider-neutral delivery-status transition parsed from a gateway webhook.
    /// <see cref="Status"/> is already mapped to the channel's canonical vocabulary
    /// (SmsStatus / WhatsAppStatus), so the orchestration services can apply it
    /// without knowing which gateway produced it.
    /// </summary>
    public sealed class DeliveryReportUpdate
    {
        /// <summary>Provider message id recorded at send time (matched against the log's MessageId).</summary>
        public required string ProviderMessageId { get; init; }

        /// <summary>Canonical delivery status (e.g. "Delivered", "Read", "Failed").</summary>
        public required string Status { get; init; }

        public DateTime? DeliveredDate { get; init; }

        public DateTime? ReadDate { get; init; }

        public string? ErrorMessage { get; init; }
    }
}
