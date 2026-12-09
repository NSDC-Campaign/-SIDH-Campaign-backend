namespace SIDH_Api.DTOs.Sms
{
    /// <summary>Summary of a bulk SMS send over a set of SIDH candidates.</summary>
    public class SmsBulkSendResult
    {
        public int TotalCandidates { get; set; }

        public int Sent { get; set; }

        public int Failed { get; set; }

        /// <summary>Set when sending stopped part way because the gateway refused for a reason every following message would hit too.</summary>
        public string? StoppedReason { get; set; }
    }
}
