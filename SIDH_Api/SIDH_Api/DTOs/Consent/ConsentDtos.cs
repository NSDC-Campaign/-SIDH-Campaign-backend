namespace SIDH_Api.DTOs.Consent
{
    /// <summary>What to record. The server fills in the time and the hashes.</summary>
    public sealed class ConsentEntry
    {
        public string ReferenceId { get; set; } = string.Empty;

        public int? CampaignId { get; set; }

        public int? FormId { get; set; }

        public long? ResponseId { get; set; }

        /// <summary>Given or Withdrawn.</summary>
        public string Event { get; set; } = "Given";

        public string Purpose { get; set; } = string.Empty;

        public string? NoticeVersion { get; set; }

        /// <summary>FormCheckbox, AgentOnCall, FormLink or Staff.</summary>
        public string Method { get; set; } = "FormCheckbox";

        public string? Channel { get; set; }
    }

    public sealed class ConsentEventResponse
    {
        public long ConsentId { get; set; }

        public int? CampaignId { get; set; }

        public int? FormId { get; set; }

        public long? ResponseId { get; set; }

        public string Event { get; set; } = string.Empty;

        public string Purpose { get; set; } = string.Empty;

        public string? NoticeVersion { get; set; }

        public string Method { get; set; } = string.Empty;

        public string? Channel { get; set; }

        public DateTime RecordedAt { get; set; }
    }

    public sealed class ConsentHistory
    {
        public int EventCount { get; set; }

        /// <summary>False when the chain fails to verify: an event was changed, forged or removed from the middle.</summary>
        public bool ChainValid { get; set; }

        public List<string> Problems { get; set; } = new();

        public List<ConsentEventResponse> Events { get; set; } = new();
    }
}
