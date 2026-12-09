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
        /// to the dialer or sent. Null when no link was recorded — recipients pushed before this
        /// was captured cannot have theirs recovered, because the link is re-minted
        /// with a new random nonce on every call and the original is unrecoverable.
        ///
        /// A bearer value: whoever holds it can submit this candidate's form. Admin
        /// views only — never candidate-facing output or an unrestricted export.
        /// </summary>
        public string? FormUrl { get; set; }

        /// <summary>
        /// Devices the candidate opened their link on, e.g. "Keypad phone" or "Android, Computer". Null when not opened
        /// (or opened before open counting started).
        /// </summary>
        public string? OpenedOn { get; set; }

        /// <summary>How many times the candidate opened their link.</summary>
        public int OpenCount { get; set; }

        /// <summary>
        /// The device the latest form was filled on, or "Agent" when an agent filled it in on a call. Null when no form
        /// has been filled.
        /// </summary>
        public string? FilledOn { get; set; }
    }
}
