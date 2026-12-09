namespace SIDH_Api.Helpers
{
    /// <summary>The states of a background send (CampaignRun) and which actions each allows.</summary>
    public static class CampaignRunStatus
    {
        /// <summary>Being sent by the background worker.</summary>
        public const string Running = "Running";

        /// <summary>Paused by the operator; Resume carries on with those not yet sent.</summary>
        public const string Paused = "Paused";

        /// <summary>
        /// Stopped by itself: the gateway refused for a reason every following message would hit too (key, credit,
        /// template), or the campaign can no longer send. Resume carries on once that is fixed.
        /// </summary>
        public const string Halted = "Halted";

        /// <summary>Everyone in the audience was handled.</summary>
        public const string Completed = "Completed";

        /// <summary>Stopped by the operator for good. A new send starts a new run (those already sent are held back).</summary>
        public const string Stopped = "Stopped";

        /// <summary>Unfinished: at most one per campaign (enforced by a unique index as well).</summary>
        public static readonly string[] Active = { Running, Paused, Halted };

        public static bool IsActive(string? status) => Is(status, Active);

        public static bool CanPause(string? status) => Is(status, Running);

        public static bool CanResume(string? status) => Is(status, Paused, Halted);

        public static bool CanStop(string? status) => Is(status, Active);

        private static bool Is(string? status, params string[] allowed) =>
            status is not null && allowed.Contains(status, StringComparer.OrdinalIgnoreCase);
    }
}
