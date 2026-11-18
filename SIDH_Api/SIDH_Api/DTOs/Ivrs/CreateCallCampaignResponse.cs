namespace SIDH_Api.DTOs.Ivrs
{
    /// <summary>Summary of a launched IVRS call batch plus the created call records.</summary>
    public class CreateCallCampaignResponse
    {
        public int CampaignId { get; set; }

        public int TotalRequested { get; set; }

        public int Initiated { get; set; }

        public int Failed { get; set; }

        public List<IvrsCallResponse> Calls { get; set; } = new();
    }
}
