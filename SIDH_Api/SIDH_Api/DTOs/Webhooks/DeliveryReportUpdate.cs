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

        /// <summary>
        /// The log row this update is for, when the provider echoed our own tracking value (WhatsApp on Tata Tele).
        /// Takes precedence over <see cref="ProviderMessageId"/>.
        /// </summary>
        public long? LogId { get; init; }

        /// <summary>
        /// Unix seconds of the send attempt the update belongs to, from the same tracking value. An update for an
        /// earlier attempt of a message that has since been sent again is ignored.
        /// </summary>
        public long? AttemptStamp { get; init; }
    }
}
