namespace SIDH_Api.Helpers
{
    /// <summary>
    /// How a person's contact history is counted, kept free of the database so the rules can be tested on their own.
    /// A "contact" is one attempt on one channel: an SMS or WhatsApp message that was sent, or a call that was started.
    /// A row that was only queued (no date and still pending) is not counted, because nobody was contacted yet.
    /// </summary>
    public static class ContactHistoryRules
    {
        public const string Sms = "SMS";
        public const string WhatsApp = "WhatsApp";
        public const string Voice = "Voice";

        public static readonly string[] Channels = { Sms, WhatsApp, Voice };

        public const string Reached = "Reached";
        public const string Failed = "Failed";
        public const string Other = "Other";

        /// <summary>One message or call from a log table.</summary>
        public sealed record Event(string Channel, int CampaignId, DateTime? Date, string? Status);

        public sealed record ChannelSummary(string Channel, int Attempts, int Reached, int Failed, int Other, DateTime? First, DateTime? Last);

        /// <summary>
        /// Reached = delivered (SMS, WhatsApp) or answered (call). Failed = the provider said it failed.
        /// Anything else (sent but not yet confirmed, pending, missed, busy-then-cancelled) is Other.
        /// </summary>
        public static string Outcome(string channel, string? status)
        {
            switch (channel)
            {
                case Sms:
                    return SmsStatus.IsDelivered(status) ? Reached : SmsStatus.IsFailed(status) ? Failed : Other;
                case WhatsApp:
                    return WhatsAppStatus.IsDelivered(status) ? Reached : WhatsAppStatus.IsFailed(status) ? Failed : Other;
                case Voice:
                    return IvrsCallStatus.IsCompleted(status) ? Reached : IvrsCallStatus.IsFailed(status) ? Failed : Other;
                default:
                    return Other;
            }
        }

        /// <summary>A row only counts once something was actually sent or dialled: it has a date, or it moved past "pending".</summary>
        public static bool IsAttempt(DateTime? date, string? status)
        {
            if (date is not null)
            {
                return true;
            }

            return !string.IsNullOrWhiteSpace(status)
                && !string.Equals(status.Trim(), "Pending", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>One summary per channel, always all three (zero when the person was never contacted that way).</summary>
        public static IReadOnlyList<ChannelSummary> Summarise(IEnumerable<Event> events)
        {
            List<Event> counted = events.ToList();
            var result = new List<ChannelSummary>();

            foreach (string channel in Channels)
            {
                List<Event> own = counted.Where(e => e.Channel == channel).ToList();
                var dates = own.Where(e => e.Date is not null).Select(e => e.Date!.Value).ToList();

                result.Add(new ChannelSummary(
                    channel,
                    own.Count,
                    own.Count(e => Outcome(channel, e.Status) == Reached),
                    own.Count(e => Outcome(channel, e.Status) == Failed),
                    own.Count(e => Outcome(channel, e.Status) == Other),
                    dates.Count > 0 ? dates.Min() : null,
                    dates.Count > 0 ? dates.Max() : null));
            }

            return result;
        }
    }
}
