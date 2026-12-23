namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Full campaign view with per-channel activity counts.</summary>
    public class CampaignDetailResponse
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public string Channel { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        public int? CreatedBy { get; set; }

        public string? CreatedByName { get; set; }

        public int? FormId { get; set; }

        public string? FormName { get; set; }

        public int? SmsTemplateId { get; set; }

        public string? SmsTemplateName { get; set; }

        public List<int> StateIds { get; set; } = new();

        /// <summary>SMS only: the template of each language it is sent in; empty when not chosen yet.</summary>
        public List<CampaignSmsTemplateChoice> SmsTemplates { get; set; } = new();

        /// <summary>Target languages ("hi", "bn"); empty = any language.</summary>
        public List<string> LanguageCodes { get; set; } = new();

        /// <summary>The dialer-side campaign (Smartflo dialer campaign ID) that receives this campaign's candidates.</summary>
        public string? DialerCampaignName { get; set; }

        /// <summary>The campaign this one follows up; null for a standalone campaign.</summary>
        public int? SourceCampaignId { get; set; }

        public string? SourceCampaignName { get; set; }

        /// <summary>Head of the follow-up series this campaign belongs to.</summary>
        public int? RootCampaignId { get; set; }

        /// <summary>All, NonResponders or Responders — who within the series this campaign targets.</summary>
        public string? AudienceMode { get; set; }

        /// <summary>Whether candidates new to SIDH since the series began are swept in.</summary>
        public bool IncludeNewCandidates { get; set; }

        public string LawfulBasis { get; set; } = "NotStated";

        public string MessageClass { get; set; } = "Service";

        public string? Purpose { get; set; }

        /// <summary>False once the campaign has pushed — the follow-up rule is then frozen.</summary>
        public bool CanEditAudience { get; set; }

        public DateTime CreatedDate { get; set; }

        public long RecipientCount { get; set; }

        public long SmsCount { get; set; }

        public long WhatsAppCount { get; set; }

        public long IvrsCount { get; set; }

        public long FormResponseCount { get; set; }

        public long DeliveredCount { get; set; }

        /// <summary>Delivered as a percentage of SMS + WhatsApp messages (0–100).</summary>
        public double DeliveryRate =>
            (SmsCount + WhatsAppCount) == 0
                ? 0
                : Math.Round((double)DeliveredCount / (SmsCount + WhatsAppCount) * 100, 1);
    }
}
