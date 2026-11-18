namespace SIDH_Api.DTOs.Ivrs
{
    /// <summary>Query, filter, sort and paging options for GET /api/ivrs/reports.</summary>
    public class IvrsReportQueryParameters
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

        /// <summary>Free-text match against reference id or provider call id.</summary>
        public string? Search { get; set; }

        /// <summary>Exact call-status filter (e.g. Completed, Failed, Missed).</summary>
        public string? Status { get; set; }

        public int? CampaignId { get; set; }

        public DateTime? FromDate { get; set; }

        public DateTime? ToDate { get; set; }

        /// <summary>One of: startedOn (default), endedOn, duration, status, campaignId, ivrsLogId.</summary>
        public string? SortBy { get; set; }

        public bool SortDescending { get; set; } = true;
    }
}
