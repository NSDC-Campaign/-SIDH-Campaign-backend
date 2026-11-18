namespace SIDH_Api.DTOs.Dashboard
{
    /// <summary>Top-level KPIs plus chart-ready breakdowns for the dashboard landing page.</summary>
    public class DashboardSummaryResponse
    {
        public int TotalCampaigns { get; set; }

        public int TotalForms { get; set; }

        public int TotalUsers { get; set; }

        public long TotalRecipients { get; set; }

        public long TotalSmsSent { get; set; }

        public long TotalWhatsAppSent { get; set; }

        public long TotalIvrsCalls { get; set; }

        public long TotalFormResponses { get; set; }

        /// <summary>Delivered SMS + WhatsApp as a percentage of all SMS + WhatsApp messages (0–100).</summary>
        public double OverallDeliveryRate { get; set; }

        /// <summary>Campaign count grouped by channel (SMS / WhatsApp / IVRS / …).</summary>
        public List<ChartPoint> CampaignsByChannel { get; set; } = new();

        /// <summary>Campaign count grouped by status (Draft / Running / Completed / …).</summary>
        public List<ChartPoint> CampaignsByStatus { get; set; } = new();

        /// <summary>Total message volume per channel — SMS vs WhatsApp vs IVRS.</summary>
        public List<ChartPoint> MessagesByChannel { get; set; } = new();
    }
}
