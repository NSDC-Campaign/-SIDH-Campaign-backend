namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>A background send and its progress (GET api/campaigns/{id}/runs/current). Counts only.</summary>
    public class CampaignRunResponse
    {
        public int RunId { get; set; }

        public int CampaignId { get; set; }

        public string Channel { get; set; } = string.Empty;

        /// <summary>Running, Paused, Halted, Completed or Stopped.</summary>
        public string Status { get; set; } = string.Empty;

        public int Total { get; set; }

        public int Sent { get; set; }

        public int Failed { get; set; }

        public int NotSent { get; set; }

        /// <summary>Sent + Failed + NotSent.</summary>
        public int Done { get; set; }

        public int Remaining { get; set; }

        /// <summary>0 to 100.</summary>
        public int Percent { get; set; }

        public int ExcludedAlreadySent { get; set; }

        public int ExcludedPending { get; set; }

        public int ExcludedOptedOut { get; set; }

        public int ExcludedWrongNumber { get; set; }

        public int ExcludedResponded { get; set; }

        public string? StoppedReason { get; set; }

        public string? LastError { get; set; }

        public DateTime CreatedDate { get; set; }

        public DateTime UpdatedDate { get; set; }

        public DateTime? FinishedDate { get; set; }

        public bool IsActive { get; set; }

        public bool CanPause { get; set; }

        public bool CanResume { get; set; }

        public bool CanStop { get; set; }
    }
}
