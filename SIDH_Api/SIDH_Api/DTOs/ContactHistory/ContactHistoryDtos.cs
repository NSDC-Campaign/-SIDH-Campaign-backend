namespace SIDH_Api.DTOs.ContactHistory
{
    public class ChannelCount
    {
        public string Channel { get; set; } = string.Empty;

        /// <summary>Messages sent or calls started on this channel.</summary>
        public int Attempts { get; set; }

        /// <summary>Delivered (SMS, WhatsApp) or answered (call).</summary>
        public int Reached { get; set; }

        public int Failed { get; set; }

        /// <summary>Sent but not confirmed, missed, or still pending.</summary>
        public int Other { get; set; }

        public DateTime? FirstContact { get; set; }

        public DateTime? LastContact { get; set; }
    }

    public class CampaignContact
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        /// <summary>The campaign's own channel (SMS, WhatsApp, AgentAssisted ...).</summary>
        public string CampaignChannel { get; set; } = string.Empty;

        public int Sms { get; set; }

        public int WhatsApp { get; set; }

        public int Voice { get; set; }

        /// <summary>The person was included in the campaign (it holds a form link for them).</summary>
        public bool Included { get; set; }

        public DateTime? FormLinkSentDate { get; set; }

        public bool FormSubmitted { get; set; }

        public DateTime? LastContact { get; set; }
    }

    public class ContactEvent
    {
        public DateTime? Date { get; set; }

        public string Channel { get; set; } = string.Empty;

        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public string? Status { get; set; }

        /// <summary>Reached, Failed or Other.</summary>
        public string Outcome { get; set; } = string.Empty;
    }

    public class ActiveNumberFlag
    {
        public string Channel { get; set; } = string.Empty;

        /// <summary>WrongNumber or InvalidNumber.</summary>
        public string Reason { get; set; } = string.Empty;

        public DateTime FlaggedDate { get; set; }
    }

    public class ActiveOptOut
    {
        public string Channel { get; set; } = string.Empty;

        public string Reason { get; set; } = string.Empty;

        public DateTime CreatedDate { get; set; }
    }

    /// <summary>
    /// How often one person was contacted, on which channels and by which campaigns. Reference ID only: the response
    /// never carries a name, a phone number or a provider error message.
    /// </summary>
    public class ContactHistoryResponse
    {
        public string ReferenceId { get; set; } = string.Empty;

        public int TotalAttempts { get; set; }

        /// <summary>How many of the channels (SMS, WhatsApp, Voice) were used at least once.</summary>
        public int ChannelsUsed { get; set; }

        public int Campaigns { get; set; }

        public DateTime? FirstContact { get; set; }

        public DateTime? LastContact { get; set; }

        public List<ChannelCount> Channels { get; set; } = new();

        public List<CampaignContact> ByCampaign { get; set; } = new();

        /// <summary>The newest contacts first, up to the limit.</summary>
        public List<ContactEvent> Timeline { get; set; } = new();

        public bool TimelineTruncated { get; set; }

        /// <summary>Do-not-contact entries in force for this person now.</summary>
        public List<ActiveOptOut> OptOuts { get; set; } = new();

        /// <summary>Active wrong-number flags (Numbers to fix): the person is left out of campaigns on these channels.</summary>
        public List<ActiveNumberFlag> NumberFlags { get; set; } = new();
    }
}
