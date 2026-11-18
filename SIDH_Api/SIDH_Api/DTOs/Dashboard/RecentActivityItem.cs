namespace SIDH_Api.DTOs.Dashboard
{
    /// <summary>A single audit-log entry, enriched with the acting user's name.</summary>
    public class RecentActivityItem
    {
        public long AuditId { get; set; }

        public int? UserId { get; set; }

        public string? UserName { get; set; }

        public string? Action { get; set; }

        public string? EntityName { get; set; }

        public string? EntityId { get; set; }

        public DateTime CreatedDate { get; set; }
    }
}
