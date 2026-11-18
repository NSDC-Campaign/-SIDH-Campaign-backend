namespace SIDH_Api.DTOs.Dashboard
{
    public class CampaignStatisticsResponse
    {
        public int TotalCampaigns { get; set; }

        public List<ChartPoint> ByStatus { get; set; } = new();

        public List<ChartPoint> ByChannel { get; set; } = new();

        /// <summary>Campaigns created per day over the trailing window (zero-filled).</summary>
        public List<ChartPoint> CampaignsOverTime { get; set; } = new();
    }
}
