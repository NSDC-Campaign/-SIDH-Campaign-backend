namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Canonical SMS delivery-status vocabulary and classification helpers. Kept
    /// in one place so the service, providers and reports agree on the strings.
    /// </summary>
    public static class SmsStatus
    {
        public const string Pending = "Pending";
        public const string Sent = "Sent";
        public const string Delivered = "Delivered";
        public const string Failed = "Failed";

        /// <summary>Statuses treated as a successful delivery.</summary>
        public static readonly string[] DeliveredStatuses = { Delivered };

        /// <summary>Statuses treated as a terminal failure (and therefore retryable).</summary>
        public static readonly string[] FailedStatuses = { Failed, "Error", "Undelivered", "Rejected" };

        public static bool IsDelivered(string? status) =>
            status is not null && DeliveredStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        public static bool IsFailed(string? status) =>
            status is not null && FailedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        /// <summary>Only failed (or unknown) messages may be retried.</summary>
        public static bool IsRetryable(string? status) => status is null || IsFailed(status);

        /// <summary>True while a message is still in flight (not delivered, not failed).</summary>
        public static bool IsPending(string? status) => !IsDelivered(status) && !IsFailed(status);
    }
}
