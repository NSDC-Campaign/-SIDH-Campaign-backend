using System.Globalization;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// How the analytics dashboard counts, kept free of the database so the rules can be tested on their own.
    ///
    /// People and contacts are counted differently, on purpose:
    ///  - A candidate is one reference ID. "Targeted", "responded" and the response rate count unique candidates, so a
    ///    person contacted on two channels (or in two campaigns) is one person.
    ///  - A communication is one message or one call. "Initiated", "delivered" and "failed" count communications.
    ///  - Responded means a form completed in full. An interaction closed early (wrong person, training not confirmed)
    ///    is a contact, never a response.
    ///
    /// The date filter chooses campaigns by the day they were created, so every count belongs to one set of campaigns
    /// and a response rate can never pass 100%.
    ///
    /// A person's state is their campaign's target state. Campaigns aimed at several states (or none) are not split by
    /// state, because a recipient's own state is not stored: splitting by the state on responses alone would count only
    /// responders and inflate those states' response rates.
    /// </summary>
    public static class AnalyticsRules
    {
        /// <summary>India Standard Time. Days and hours on the dashboard are Indian days and hours.</summary>
        public const int IstOffsetMinutes = 330;

        public const int MaxStates = 40;
        public const int MaxRangeDays = 3 * 366;

        // Channel keys the dashboard uses (and accepts in the filter).
        public const string WhatsApp = "WhatsApp";
        public const string Sms = "SMS";
        public const string Ivr = "IVR";
        public const string AgentCalling = "AgentCalling";
        public const string FormLink = "FormLink";

        public static readonly string[] ChannelKeys = { WhatsApp, Sms, Ivr, AgentCalling };

        // Outcome of one communication.
        public const string Delivered = "Delivered";
        public const string Failed = "Failed";
        public const string Pending = "Pending";

        // Call outcomes, in display order.
        public const string Answered = "Answered";
        public const string NotAnswered = "Not answered";
        public const string Busy = "Busy";
        public const string CallFailed = "Failed";
        public const string InProgress = "In progress";
        public const string CallbackRequested = "Callback requested";

        public static readonly string[] CallOutcomes = { Answered, NotAnswered, Busy, CallFailed, InProgress, CallbackRequested };

        /// <summary>A campaign's channel as a dashboard channel key.</summary>
        public static string ChannelOf(string? campaignChannel) =>
            (campaignChannel ?? string.Empty).Trim().ToUpperInvariant() switch
            {
                "WHATSAPP" => WhatsApp,
                "SMS" => Sms,
                "IVRS" => Ivr,
                "AGENTASSISTED" => AgentCalling,
                _ => FormLink,
            };

        public static string LabelOf(string channelKey) => channelKey switch
        {
            WhatsApp => "WhatsApp",
            Sms => "SMS",
            Ivr => "IVR",
            AgentCalling => "Agent Calling",
            _ => "Form link",
        };

        /// <summary>The campaign channel values (as stored) that a set of dashboard channel keys stands for.</summary>
        public static IReadOnlyList<string> CampaignChannelsFor(IEnumerable<string> channelKeys)
        {
            var result = new List<string>();
            foreach (string key in channelKeys)
            {
                switch (key)
                {
                    case WhatsApp: result.Add(CampaignChannel.WhatsApp); break;
                    case Sms: result.Add(CampaignChannel.Sms); break;
                    case Ivr: result.Add(CampaignChannel.Ivrs); break;
                    case AgentCalling: result.Add(CampaignChannel.AgentAssisted); break;
                }
            }

            return result;
        }

        /// <summary>Calls are IVR or agent calls depending on the campaign that placed them.</summary>
        public static bool IsCallChannel(string channelKey) => channelKey is Ivr or AgentCalling;

        /// <summary>Delivered, failed or still pending, for a message or call status from any channel.</summary>
        public static string OutcomeOf(string channelKey, string? status)
        {
            if (IsCallChannel(channelKey))
            {
                return IvrsCallStatus.IsCompleted(status) ? Delivered : IvrsCallStatus.IsFailed(status) ? Failed : Pending;
            }

            if (WhatsAppStatus.IsDelivered(status) || SmsStatus.IsDelivered(status))
            {
                return Delivered;
            }

            return WhatsAppStatus.IsFailed(status) || SmsStatus.IsFailed(status) ? Failed : Pending;
        }

        /// <summary>The call-outcome group a call status falls in.</summary>
        public static string CallOutcomeOf(string? status)
        {
            if (IvrsCallStatus.IsCompleted(status)) return Answered;
            if (string.Equals(status, IvrsCallStatus.Busy, StringComparison.OrdinalIgnoreCase)) return Busy;
            if (IvrsCallStatus.IsFailed(status)) return CallFailed;
            if (IvrsCallStatus.IsMissed(status)) return NotAnswered;
            if (string.Equals(status, IvrsCallStatus.CallbackRequested, StringComparison.OrdinalIgnoreCase)) return CallbackRequested;
            return InProgress;
        }

        /// <summary>Part of a whole as a percentage with one decimal; 0 when there is no whole.</summary>
        public static double Rate(long part, long whole) =>
            whole <= 0 ? 0 : Math.Round(Math.Min(part, whole) * 100.0 / whole, 1);

        /// <summary>Everyone targeted who did not respond. Never negative.</summary>
        public static long NonResponded(long targeted, long responded) => Math.Max(0, targeted - responded);

        /// <summary>Percentage change from the previous period; null when there is nothing to compare with.</summary>
        public static double? Change(double current, double previous)
        {
            if (previous == 0)
            {
                return null;
            }

            return Math.Round((current - previous) * 100.0 / previous, 1);
        }

        /// <summary>The window of the same length that ends the day before <paramref name="from"/>.</summary>
        public static (DateOnly From, DateOnly To) PreviousWindow(DateOnly from, DateOnly to)
        {
            int days = to.DayNumber - from.DayNumber + 1;
            return (from.AddDays(-days), from.AddDays(-1));
        }

        /// <summary>The start of an Indian calendar day, as the UTC time the database stores.</summary>
        public static DateTime UtcStartOf(DateOnly day) =>
            day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified).AddMinutes(-IstOffsetMinutes);

        /// <summary>Monday = 0 … Sunday = 6, the order of the heatmap rows.</summary>
        public static int WeekdayIndex(DateTime day) => ((int)day.DayOfWeek + 6) % 7;

        /// <summary>A checked filter, or the reason it was refused.</summary>
        public sealed record Filter(DateOnly? From, DateOnly? To, IReadOnlyList<int> StateIds, IReadOnlyList<string> Channels, int? CampaignId);

        /// <summary>
        /// Reads the raw query values. States and channels are comma-separated. An empty list means "all". Unknown
        /// channels, a reversed or over-long range and too many states are refused rather than silently ignored.
        /// </summary>
        public static (Filter? Filter, string? Error) ParseFilter(DateOnly? from, DateOnly? to, string? stateIds, string? channels, int? campaignId)
        {
            if (from is not null && to is not null && from > to)
            {
                return (null, "The start date must be on or before the end date.");
            }

            if (from is not null && to is not null && to.Value.DayNumber - from.Value.DayNumber > MaxRangeDays)
            {
                return (null, "Choose a range of three years or less.");
            }

            var states = new List<int>();
            foreach (string part in Split(stateIds))
            {
                if (!int.TryParse(part, out int id) || id <= 0)
                {
                    return (null, $"'{part}' is not a state.");
                }

                if (!states.Contains(id)) states.Add(id);
            }

            if (states.Count > MaxStates)
            {
                return (null, "Too many states selected.");
            }

            var keys = new List<string>();
            foreach (string part in Split(channels))
            {
                string? key = ChannelKeys.FirstOrDefault(k => string.Equals(k, part, StringComparison.OrdinalIgnoreCase));
                if (key is null)
                {
                    return (null, $"'{part}' is not a channel.");
                }

                if (!keys.Contains(key)) keys.Add(key);
            }

            // Every channel ticked is the same as no channel filter (and keeps older form-link campaigns in view).
            if (keys.Count == ChannelKeys.Length)
            {
                keys.Clear();
            }

            if (campaignId is <= 0)
            {
                return (null, "That is not a campaign.");
            }

            return (new Filter(from, to, states, keys, campaignId), null);
        }

        private static IEnumerable<string> Split(string? value) =>
            (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // ------------------------------------------------------------------ people's histories

        // A person's campaigns are packed into whole numbers: each campaign has a fixed place of six bits holding the sum of
        // the flags below, ten campaigns to a number.

        /// <summary>The person is a recipient of this campaign.</summary>
        public const int PresentFlag = 8;
        public const int RespondedFlag = 1;
        public const int InitiatedFlag = 2;
        public const int ReachedFlag = 4;
        public const int BitsPerCampaign = 6;
        public const int CampaignsPerNumber = 10;

        /// <summary>One campaign in a person's history; the index is its place in the list the numbers were packed from.</summary>
        public readonly record struct HistoryEntry(int CampaignIndex, bool Responded, bool Initiated, bool Reached);

        /// <summary>
        /// Reads the numbers ("10,0,704") back into campaigns. Null when they do not add up to <paramref name="entries"/>
        /// single recipient rows, i.e. a campaign lists the person more than once.
        /// </summary>
        public static List<HistoryEntry>? UnpackHistory(string packed, int campaignCount, int entries)
        {
            string[] numbers = packed.Split(',');
            var history = new List<HistoryEntry>(entries);
            for (int i = 0; i < campaignCount; i++)
            {
                long number = long.Parse(numbers[i / CampaignsPerNumber], NumberStyles.None, CultureInfo.InvariantCulture);
                int flags = (int)(number >> (BitsPerCampaign * (i % CampaignsPerNumber))) & ((1 << BitsPerCampaign) - 1);
                if (flags == 0)
                {
                    continue;
                }

                if (flags < PresentFlag || flags >= PresentFlag * 2)
                {
                    return null;
                }

                history.Add(new HistoryEntry(i, (flags & RespondedFlag) != 0, (flags & InitiatedFlag) != 0, (flags & ReachedFlag) != 0));
            }

            return history.Count == entries ? history : null;
        }
    }
}
