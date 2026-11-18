namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Projection of a campaign recipient (the internal Token is not exposed).</summary>
    public class CampaignRecipientResponse
    {
        public long CampaignRecipientId { get; set; }

        public int CampaignId { get; set; }

        public string ReferenceId { get; set; } = string.Empty;

        public string? DeliveryStatus { get; set; }

        public bool FormSubmitted { get; set; }

        public DateTime? SentDate { get; set; }

        public DateTime? DeliveredDate { get; set; }

        public DateTime? SubmittedDate { get; set; }

        /// <summary>
        /// The candidate's personal form link, composed from the code actually handed
        /// to Ozonetel. Null when no link was recorded — recipients pushed before this
        /// was captured cannot have theirs recovered, because the link is re-minted
        /// with a new random nonce on every call and the original is unrecoverable.
        ///
        /// A bearer value: whoever holds it can submit this candidate's form. Admin
        /// views only — never candidate-facing output or an unrestricted export.
        /// </summary>
        public string? FormUrl { get; set; }
    }
}
