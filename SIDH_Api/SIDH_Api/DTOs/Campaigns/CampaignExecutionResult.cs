namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Summary of a bulk campaign execution against the SIDH candidate list.</summary>
    public class CampaignExecutionResult
    {
        public int CampaignId { get; set; }

        public string Channel { get; set; } = string.Empty;

        public int TotalCandidates { get; set; }

        public int Sent { get; set; }

        public int Failed { get; set; }

        /// <summary>Non-responders from an earlier campaign that were held back.</summary>
        public int ExcludedPending { get; set; }

        /// <summary>Candidates this campaign had already contacted and were not sent again.</summary>
        public int ExcludedAlreadySent { get; set; }

        /// <summary>Candidates dropped because they already submitted this campaign's form.</summary>
        public int ExcludedResponded { get; set; }

        /// <summary>Left out because the person asked not to be contacted on this channel (do-not-contact list). Not a choice the operator can undo here.</summary>
        public int ExcludedOptedOut { get; set; }

        /// <summary>Left out because their number is flagged as wrong (Numbers to fix).</summary>
        public int ExcludedWrongNumber { get; set; }

        /// <summary>
        /// Set when sending stopped part way because the gateway refused for a reason every following message would hit
        /// too (an expired API key, no credit, an inactive template). The candidates after that point were not sent.
        /// </summary>
        public string? StoppedReason { get; set; }
    }
}
