namespace SIDH_Api.DTOs.Ivrs
{
    /// <summary>Bulk-retry options for failed / unanswered IVRS calls.</summary>
    public class RetryCallsRequest
    {
        /// <summary>Restrict the retry to a single campaign (all campaigns when null).</summary>
        public int? CampaignId { get; set; }

        /// <summary>Safety cap on how many calls to re-dial in one call.</summary>
        public int? MaxCalls { get; set; }
    }

    /// <summary>Summary of a bulk retry run.</summary>
    public class RetryCallsResponse
    {
        public int Attempted { get; set; }

        public int Succeeded { get; set; }

        public int Failed { get; set; }
    }
}
