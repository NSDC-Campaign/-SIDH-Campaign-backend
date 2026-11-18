namespace SIDH_Api.DTOs.Ivrs
{
    /// <summary>Projection of an IVRS call-log row — never exposes the EF entity.</summary>
    public class IvrsCallResponse
    {
        public long IvrsLogId { get; set; }

        public int CampaignId { get; set; }

        public string? CampaignName { get; set; }

        public string ReferenceId { get; set; } = string.Empty;

        public string? CallId { get; set; }

        public string? CallStatus { get; set; }

        public int? DurationSeconds { get; set; }

        public string? RecordingUrl { get; set; }

        public DateTime? StartedOn { get; set; }

        public DateTime? EndedOn { get; set; }
    }
}
