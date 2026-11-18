namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Query, filter, sort and paging options for GET /api/campaigns.</summary>
    public class CampaignQueryParameters
    {
        private const int MaxPageSize = 100;
        private int _page = 1;
        private int _pageSize = 20;

        public int Page
        {
            get => _page;
            set => _page = value < 1 ? 1 : value;
        }

        public int PageSize
        {
            get => _pageSize;
            set => _pageSize = value < 1 ? 20 : Math.Min(value, MaxPageSize);
        }

        /// <summary>Free-text match against campaign name.</summary>
        public string? Search { get; set; }

        public string? Status { get; set; }

        public string? Channel { get; set; }

        public int? CreatedBy { get; set; }

        public DateTime? FromDate { get; set; }

        public DateTime? ToDate { get; set; }

        /// <summary>One of: createdDate (default), name, status, channel, recipients, campaignId.</summary>
        public string? SortBy { get; set; }

        public bool SortDescending { get; set; } = true;
    }
}
