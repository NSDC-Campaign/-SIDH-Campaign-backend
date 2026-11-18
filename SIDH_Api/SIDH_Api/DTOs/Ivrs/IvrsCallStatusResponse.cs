namespace SIDH_Api.DTOs.Ivrs
{
    public class IvrsCallStatusResponse
    {
        public long IvrsLogId { get; set; }

        public string? CallStatus { get; set; }

        public string? CallId { get; set; }

        public int? DurationSeconds { get; set; }

        public string? RecordingUrl { get; set; }

        public DateTime? StartedOn { get; set; }

        public DateTime? EndedOn { get; set; }
    }
}
