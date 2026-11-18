namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>A single audit-trail entry for a campaign (its change history).</summary>
    public class CampaignHistoryEntry
    {
        public long AuditId { get; set; }

        public int? UserId { get; set; }

        public string? UserName { get; set; }

        public string? Action { get; set; }

        public DateTime CreatedDate { get; set; }
    }
}
