namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Campaign lifecycle vocabulary and the allowed source states for each
    /// transition — a small state machine enforced by the service.
    /// </summary>
    public static class CampaignStatus
    {
        public const string Draft = "Draft";
        public const string Scheduled = "Scheduled";
        public const string Running = "Running";
        public const string Stopped = "Stopped";
        public const string Completed = "Completed";
        public const string Failed = "Failed";
        public const string Cancelled = "Cancelled";

        public static readonly string[] All = { Draft, Scheduled, Running, Stopped, Completed, Failed, Cancelled };

        /// <summary>Statuses a campaign may be started from.</summary>
        public static readonly string[] StartableFrom = { Draft, Scheduled, Stopped, Failed };

        /// <summary>Statuses a campaign may be stopped from.</summary>
        public static readonly string[] StoppableFrom = { Running, Scheduled };

        /// <summary>Statuses a campaign may be scheduled from.</summary>
        public static readonly string[] SchedulableFrom = { Draft, Stopped };

        /// <summary>Statuses a campaign may be retried from.</summary>
        public static readonly string[] RetryableFrom = { Failed, Stopped };

        /// <summary>Statuses whose name/channel may still be edited.</summary>
        public static readonly string[] EditableFrom = { Draft, Scheduled, Stopped };

        /// <summary>Statuses a campaign may be deleted from (also requires no activity).</summary>
        public static readonly string[] DeletableFrom = { Draft, Cancelled, Failed };

        /// <summary>
        /// Statuses from which a campaign may still send messages or place calls.
        ///
        /// The security assessment (finding 14) found that stopping a campaign
        /// changed only what the interface offered: the send APIs kept working when
        /// a captured request was replayed with a valid token. A stopped, cancelled,
        /// completed or failed campaign must not reach a candidate, and that has to
        /// be decided server-side on every request rather than by what the operator
        /// can see on screen.
        /// </summary>
        public static readonly string[] SendableFrom = { Draft, Scheduled, Running };

        public static bool Allows(string[] allowedSources, string? current) =>
            current is not null && allowedSources.Contains(current, StringComparer.OrdinalIgnoreCase);

        /// <summary>True when a campaign in this status is still permitted to contact candidates.</summary>
        public static bool CanSend(string? current) => Allows(SendableFrom, current);

        /// <summary>
        /// The refusal message for a campaign that is no longer allowed to send.
        /// Names the status so the operator understands why, without disclosing
        /// anything a caller could not already see on the campaign itself.
        /// </summary>
        public static string SendBlockedMessage(string? current) =>
            $"This campaign is {current ?? "not active"} and can no longer send. "
            + "Start the campaign again if you need to contact more candidates.";
    }
}
