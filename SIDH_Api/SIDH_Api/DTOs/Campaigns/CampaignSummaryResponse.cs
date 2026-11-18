namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Lightweight campaign row for list views.</summary>
    public class CampaignSummaryResponse
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public string Channel { get; set; } = string.Empty;

        public string Status { get; set; } = string.Empty;

        public int? CreatedBy { get; set; }

        public string? CreatedByName { get; set; }

        public int? FormId { get; set; }

        /// <summary>The campaign this one follows up; null for a standalone campaign.</summary>
        public int? SourceCampaignId { get; set; }

        public string? SourceCampaignName { get; set; }

        /// <summary>All, NonResponders or Responders — who within the series this campaign targets.</summary>
        public string? AudienceMode { get; set; }

        public string LawfulBasis { get; set; } = "NotStated";

        public string MessageClass { get; set; } = "Service";

        public string? Purpose { get; set; }

        public DateTime CreatedDate { get; set; }

        public long RecipientCount { get; set; }
    }
}
