namespace SIDH_Api.DTOs.WhatsApp
{
    /// <summary>Query, filter, sort and paging options for GET /api/whatsapp/logs.</summary>
    public class WhatsAppLogQueryParameters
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

        /// <summary>Free-text match against reference id, provider message id, or template name.</summary>
        public string? Search { get; set; }

        /// <summary>Exact delivery-status filter (e.g. Sent, Delivered, Read, Failed).</summary>
        public string? Status { get; set; }

        /// <summary>Restrict to a single template name.</summary>
        public string? TemplateName { get; set; }

        public int? CampaignId { get; set; }

        public DateTime? FromDate { get; set; }

        public DateTime? ToDate { get; set; }

        /// <summary>One of: sentDate (default), deliveredDate, readDate, status, campaignId, whatsAppLogId.</summary>
        public string? SortBy { get; set; }

        public bool SortDescending { get; set; } = true;
    }
}
