namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Per-campaign analytics, chart-ready.</summary>
    public class CampaignDashboardResponse
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public string Channel { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        public long RecipientCount { get; set; }

        public long SmsCount { get; set; }

        public long WhatsAppCount { get; set; }

        public long IvrsCount { get; set; }

        /// <summary>Completed responses only — interactions closed early are counted in <see cref="FormClosedCount"/>.</summary>
        public long FormResponseCount { get; set; }

        public long DeliveredCount { get; set; }

        public double DeliveryRate { get; set; }

        /// <summary>People the campaign's message was submitted for (SMS has no delivery report).</summary>
        public long SubmittedCount { get; set; }

        /// <summary>People who opened their form link.</summary>
        public long FormOpenedCount { get; set; }

        /// <summary>Recipients who answered the survey in full.</summary>
        public long FormSubmittedCount { get; set; }

        public double FormSubmissionRate { get; set; }

        /// <summary>
        /// Interactions that reached the candidate but closed before the survey was
        /// answered — wrong number, training not confirmed (agreement clause 7).
        /// Reported separately so a lower response count is explained rather than
        /// read as candidates refusing to answer.
        /// </summary>
        public long FormClosedCount { get; set; }

        /// <summary>Closed interactions broken down by disposition code.</summary>
        public List<CampaignBreakdownItem> ClosedByDisposition { get; set; } = new();

        /// <summary>Recipient count grouped by delivery status.</summary>
        public List<CampaignBreakdownItem> RecipientsByStatus { get; set; } = new();

        /// <summary>Message volume per channel (SMS / WhatsApp / IVRS).</summary>
        public List<CampaignBreakdownItem> MessagesByChannel { get; set; } = new();

        /// <summary>Calls agents made from the dialer for this campaign (agent-assisted), from the dialer's webhooks.</summary>
        public long DialerCallCount { get; set; }

        /// <summary>Of those, calls the candidate answered.</summary>
        public long DialerAnsweredCount { get; set; }

        /// <summary>Dialer calls by the disposition the agent chose ("No disposition" when none was set).</summary>
        public List<CampaignBreakdownItem> DialerCallsByDisposition { get; set; } = new();

        /// <summary>Dialer calls by how they ended (Completed, NoAnswer, Busy, Failed).</summary>
        public List<CampaignBreakdownItem> DialerCallsByOutcome { get; set; } = new();

        /// <summary>Candidates this campaign's calls flagged as having a wrong number, still flagged now.</summary>
        public long WrongNumbersFlagged { get; set; }

        /// <summary>Most recent audit-trail entries for this campaign.</summary>
        public List<CampaignHistoryEntry> RecentHistory { get; set; } = new();
    }

    public class CampaignBreakdownItem
    {
        public string Label { get; set; } = string.Empty;

        public long Value { get; set; }
    }
}
