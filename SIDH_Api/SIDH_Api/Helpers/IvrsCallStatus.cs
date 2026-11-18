namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Canonical IVRS call-status vocabulary and classification helpers, shared by
    /// the service, providers and analytics so everyone agrees on the strings.
    /// </summary>
    public static class IvrsCallStatus
    {
        public const string Pending = "Pending";
        public const string Ringing = "Ringing";
        public const string InProgress = "InProgress";
        public const string Completed = "Completed";
        public const string Failed = "Failed";
        public const string Missed = "Missed";
        public const string Busy = "Busy";
        public const string NoAnswer = "NoAnswer";
        public const string Cancelled = "Cancelled";
        public const string CallbackRequested = "CallbackRequested";

        /// <summary>Statuses that count as a successfully connected call.</summary>
        public static readonly string[] CompletedStatuses = { Completed, "Answered" };

        public static readonly string[] FailedStatuses = { Failed, "Error", Busy };

        public static readonly string[] MissedStatuses = { Missed, NoAnswer, "No Answer", Cancelled };

        /// <summary>Statuses that may be re-dialled (failed or unanswered — never completed/in-progress).</summary>
        public static readonly string[] RetryableStatuses = { Failed, "Error", Busy, Missed, NoAnswer, "No Answer", Cancelled };

        /// <summary>Statuses for a call still in flight.</summary>
        public static readonly string[] ActiveStatuses = { Pending, Ringing, InProgress };

        public static bool IsCompleted(string? status) =>
            status is not null && CompletedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        public static bool IsFailed(string? status) =>
            status is not null && FailedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        public static bool IsMissed(string? status) =>
            status is not null && MissedStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        public static bool IsRetryable(string? status) =>
            status is null || RetryableStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);

        public static bool IsActive(string? status) =>
            status is not null && ActiveStatuses.Contains(status, StringComparer.OrdinalIgnoreCase);
    }
}
