using SIDH_Api.DTOs.Candidates;

namespace SIDH_Api.Helpers
{
    /// <summary>What the Candidates page can be filtered by, and the checks on its filters.</summary>
    public static class CandidateStatus
    {
        /// <summary>A campaign meant to contact them and did not (see <see cref="SkipReason"/>).</summary>
        public const string Skipped = "Skipped";

        /// <summary>An SMS campaign sent to them.</summary>
        public const string SmsSent = "SmsSent";

        /// <summary>They completed a form.</summary>
        public const string Responded = "Responded";

        /// <summary>Contacted (message sent or handed to the dialer), and no completed form.</summary>
        public const string NotResponded = "NotResponded";

        /// <summary>In the NSDC data, and not contacted by any campaign (or by the chosen one).</summary>
        public const string NotContacted = "NotContacted";

        public static readonly IReadOnlyList<string> All = new[] { Skipped, SmsSent, Responded, NotResponded, NotContacted };

        public const int MinSearchLength = 3;
        public const int MaxSearchLength = 100;

        /// <summary>Tidies the filters in place; returns what is wrong with them, or null.</summary>
        public static string? Check(CandidateSearchQuery q)
        {
            q.Status = Blank(q.Status);
            q.Reason = Blank(q.Reason);
            q.Search = Blank(q.Search);

            if (q.Status is not null)
            {
                q.Status = All.FirstOrDefault(s => string.Equals(s, q.Status, StringComparison.OrdinalIgnoreCase));
                if (q.Status is null) return "Unknown status.";
            }

            if (q.Search is { Length: < MinSearchLength }) return $"Type at least {MinSearchLength} characters of the reference ID.";
            if (q.Search is { Length: > MaxSearchLength }) return "That reference ID is too long.";
            if (q.Status is null && q.Search is null) return "Choose a status, or type a reference ID.";

            if (q.Reason is not null)
            {
                if (q.Status != Skipped) return "A reason goes with the status Skipped only.";
                q.Reason = SkipReason.All.FirstOrDefault(r => string.Equals(r, q.Reason, StringComparison.OrdinalIgnoreCase));
                if (q.Reason is null) return "Unknown reason.";
            }

            if (q.From is not null || q.To is not null)
            {
                if (q.Status is null or NotContacted) return "Dates need a status that has a date.";
                if (q.From is { } from && q.To is { } to && from > to) return "The start date must be on or before the end date.";
            }

            if (q.StateId is <= 0) return "Unknown state.";
            return q.CampaignId is <= 0 ? "Unknown campaign." : null;
        }

        /// <summary>How many filters narrow the list, for the audit entry (never their values).</summary>
        public static int FilterCount(CandidateSearchQuery q) =>
            new[] { q.Status is not null, q.Reason is not null, q.StateId is not null, q.CampaignId is not null, q.From is not null || q.To is not null }
                .Count(set => set);

        /// <summary>What "contacted" was, by the campaign's channel.</summary>
        public static string ContactLabel(string? channel) => channel switch
        {
            CampaignChannel.Sms => "SMS sent",
            CampaignChannel.WhatsApp => "WhatsApp sent",
            CampaignChannel.AgentAssisted => "Sent to dialer",
            _ => "Contacted",
        };

        private static string? Blank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }
}
