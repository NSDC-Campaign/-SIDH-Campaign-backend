namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Why a campaign did not contact a candidate it meant to (dbo.CampaignSkips.Reason). People the campaign already
    /// reached (sent before, or already answered) are not skipped: they were contacted.
    /// </summary>
    public static class SkipReason
    {
        /// <summary>No number, or one that is not a valid Indian mobile number.</summary>
        public const string NoMobile = "NoMobile";

        /// <summary>They asked not to be contacted on this channel.</summary>
        public const string OptedOut = "OptedOut";

        /// <summary>An agent flagged their number as wrong.</summary>
        public const string WrongNumber = "WrongNumber";

        /// <summary>Held back because they did not answer an earlier campaign.</summary>
        public const string HeldBack = "HeldBack";

        /// <summary>Tried, but the gateway or dialer refused or failed.</summary>
        public const string SendFailed = "SendFailed";

        /// <summary>Not sent for another reason (see Detail), e.g. no template in their language.</summary>
        public const string NotSent = "NotSent";

        /// <summary>All reasons, in the order the page shows them.</summary>
        public static readonly IReadOnlyList<string> All = new[] { NoMobile, OptedOut, WrongNumber, HeldBack, SendFailed, NotSent };

        public static string Label(string reason) => reason switch
        {
            NoMobile => "No valid mobile number",
            OptedOut => "Asked not to be contacted",
            WrongNumber => "Number flagged as wrong",
            HeldBack => "Did not answer an earlier campaign",
            SendFailed => "Sending failed",
            NotSent => "Not sent (other reason)",
            _ => reason,
        };

        public static bool IsKnown(string? reason) => reason is not null && All.Contains(reason);
    }
}
