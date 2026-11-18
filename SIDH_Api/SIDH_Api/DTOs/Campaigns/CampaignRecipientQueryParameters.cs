namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>Query, filter, sort and paging options for GET /api/campaigns/{id}/recipients.</summary>
    public class CampaignRecipientQueryParameters
    {
        private const int MaxPageSize = 200;
        private int _page = 1;
        private int _pageSize = 25;

        public int Page
        {
            get => _page;
            set => _page = value < 1 ? 1 : value;
        }

        public int PageSize
        {
            get => _pageSize;
            set => _pageSize = value < 1 ? 25 : Math.Min(value, MaxPageSize);
        }

        /// <summary>Free-text match against the recipient reference id.</summary>
        public string? Search { get; set; }

        public string? DeliveryStatus { get; set; }

        public bool? FormSubmitted { get; set; }

        /// <summary>One of: recipientId (default), reference, status.</summary>
        public string? SortBy { get; set; }

        public bool SortDescending { get; set; } = false;
    }
}
