namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Canonical WhatsApp delivery-status vocabulary and classification helpers.
    /// A "Read" message is also "Delivered", which the helpers account for.
    /// </summary>
    public static class WhatsAppStatus
    {
        public const string Pending = "Pending";
        public const string Sent = "Sent";
        public const string Delivered = "Delivered";
        public const string Read = "Read";
        public const string Failed = "Failed";

        /// <summary>Read implies delivered, so both count toward delivery.</summary>
        public static readonly string[] DeliveredStatuses = { Delivered, Read };

        public static readonly string[] ReadStatuses = { Read };

        public static readonly string[] FailedStatuses = { Failed, "Error", "Undelivered", "Rejected" };

        public static bool IsDelivered(string? status) =>
            status is not null && DeliveredStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        public static bool IsRead(string? status) =>
            status is not null && ReadStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        public static bool IsFailed(string? status) =>
            status is not null && FailedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        /// <summary>Only failed (or unknown) messages may be retried.</summary>
        public static bool IsRetryable(string? status) => status is null || IsFailed(status);

        /// <summary>True while a message is still in flight (not delivered/read, not failed).</summary>
        public static bool IsPending(string? status) => !IsDelivered(status) && !IsFailed(status);
    }
}
