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

        /// <summary>Stopped only because Tata Tele has too many campaigns running: wait, then resume. See StoppedReason for its own words.</summary>
        public bool GatewayBusy { get; set; }

        public string? LastError { get; set; }

        public DateTime CreatedDate { get; set; }

        public DateTime UpdatedDate { get; set; }

        public DateTime? FinishedDate { get; set; }

        public bool IsActive { get; set; }

        public bool CanPause { get; set; }

        public bool CanResume { get; set; }

        public bool CanStop { get; set; }

        /// <summary>True when this send goes out as files (Tata Tele bulk SMS).</summary>
        public bool ByFile { get; set; }

        /// <summary>Files so far, newest last. Refused ones stay listed with the reason.</summary>
        public List<CampaignSmsFileResponse> Files { get; set; } = new();

        public int FilesSubmitted { get; set; }

        /// <summary>About how many files the whole send needs; a file can also end early at the size limit.</summary>
        public int FilesExpected { get; set; }
    }
}
