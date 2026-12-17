namespace SIDH_Api.DTOs.Analytics
{
    /// <summary>
    /// Everything the analytics dashboard draws, in one response, for one set of filters. Counts only: no names,
    /// phone numbers or reference IDs. See <see cref="Helpers.AnalyticsRules"/> for what each number means.
    /// </summary>
    public class AnalyticsDashboardResponse
    {
        public string? From { get; set; }
        public string? To { get; set; }

        /// <summary>The window the change figures compare with; null for "all time".</summary>
        public string? PreviousFrom { get; set; }
        public string? PreviousTo { get; set; }

        public AnalyticsKpis Kpis { get; set; } = new();

        /// <summary>The same figures for the previous window; null when there is none.</summary>
        public AnalyticsKpis? PreviousKpis { get; set; }

        public List<AnalyticsStateRow> States { get; set; } = new();
        public List<AnalyticsChannelRow> Channels { get; set; } = new();

        /// <summary>Unique candidates at each step: targeted, initiated, delivered or connected, responded.</summary>
        public List<AnalyticsStage> Funnel { get; set; } = new();

        /// <summary>Per channel, only the steps that channel has (no "read" for SMS, no "delivered" for calls).</summary>
        public List<AnalyticsChannelFunnel> DeliveryFunnels { get; set; } = new();

        /// <summary>One point per Indian calendar day that had activity.</summary>
        public List<AnalyticsDailyPoint> Timeline { get; set; } = new();

        /// <summary>Communications by weekday (Monday = 0) and hour (0–23), Indian time.</summary>
        public List<AnalyticsHeatCell> Heatmap { get; set; } = new();

        public List<AnalyticsNamedCount> CampaignStatuses { get; set; } = new();
        public List<AnalyticsCampaignRow> TopCampaigns { get; set; } = new();
        public List<AnalyticsNamedCount> CallOutcomes { get; set; } = new();

        /// <summary>Candidates the campaigns in view meant to contact (SMS, dialer) but did not, by reason, still not reached.</summary>
        public List<AnalyticsNamedCount> Skipped { get; set; } = new();

        /// <summary>Null when no agent-calling campaign is in view.</summary>
        public AnalyticsAgentCalling? AgentCalling { get; set; }

        public List<AnalyticsAgentRow> Agents { get; set; } = new();

        /// <summary>Choices for the filter bar.</summary>
        public List<AnalyticsOption> StateOptions { get; set; } = new();
        public List<AnalyticsCampaignOption> CampaignOptions { get; set; } = new();
    }

    public class AnalyticsKpis
    {
        public int Campaigns { get; set; }
        public long Targeted { get; set; }
        public long Initiated { get; set; }
        public long Delivered { get; set; }
        public long Responded { get; set; }
        public long NonResponded { get; set; }
        public double ResponseRate { get; set; }
        public long Failed { get; set; }
    }

    public class AnalyticsStateRow
    {
        /// <summary>Null for candidates whose state is not recorded (see AnalyticsRules).</summary>
        public int? StateId { get; set; }
        public string StateName { get; set; } = string.Empty;
        public int Campaigns { get; set; }
        public long Targeted { get; set; }
        public long Responded { get; set; }
        public long NonResponded { get; set; }
        public double ResponseRate { get; set; }

        /// <summary>The same people split by their campaign's channel (the map's pie for this state).</summary>
        public List<AnalyticsStateChannel> Channels { get; set; } = new();
    }

    /// <summary>People of one state reached through one channel.</summary>
    public class AnalyticsStateChannel
    {
        public string Channel { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public long Targeted { get; set; }
        public long Responded { get; set; }
        public double ResponseRate { get; set; }
    }

    public class AnalyticsChannelRow
    {
        public string Channel { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public int Campaigns { get; set; }
        public long Initiated { get; set; }
        public long Delivered { get; set; }
        public long Failed { get; set; }
        public long Pending { get; set; }
        public long Targeted { get; set; }
        public long Responded { get; set; }
        public long NonResponded { get; set; }
        public double ResponseRate { get; set; }
    }

    public class AnalyticsStage
    {
        public string Key { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public long Value { get; set; }
    }

    public class AnalyticsChannelFunnel
    {
        public string Channel { get; set; } = string.Empty;
        public string Label { get; set; } = string.Empty;
        public List<AnalyticsStage> Stages { get; set; } = new();
    }

    public class AnalyticsDailyPoint
    {
        /// <summary>yyyy-MM-dd, Indian calendar day.</summary>
        public string Date { get; set; } = string.Empty;

        /// <summary>Unique candidates in campaigns created that day.</summary>
        public long Targeted { get; set; }
        public long Initiated { get; set; }
        public long Delivered { get; set; }

        /// <summary>Unique candidates who completed a form that day.</summary>
        public long Responded { get; set; }
    }

    public class AnalyticsHeatCell
    {
        public int Day { get; set; }
        public int Hour { get; set; }
        public long Value { get; set; }
    }

    public class AnalyticsNamedCount
    {
        public string Label { get; set; } = string.Empty;
        public long Value { get; set; }
    }

    public class AnalyticsCampaignRow
    {
        public int CampaignId { get; set; }
        public string CampaignName { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public long Targeted { get; set; }
        public long Responded { get; set; }
        public double ResponseRate { get; set; }
    }

    public class AnalyticsAgentCalling
    {
        /// <summary>Calls placed by the dialer.</summary>
        public long TotalCalls { get; set; }

        /// <summary>Calls answered.</summary>
        public long Connected { get; set; }

        /// <summary>Unique candidates whose survey the agent completed.</summary>
        public long Successful { get; set; }

        /// <summary>Unique candidates sent to the dialer and not yet reached.</summary>
        public long Pending { get; set; }
    }

    public class AnalyticsAgentRow
    {
        public string AgentId { get; set; } = string.Empty;

        /// <summary>Interactions the agent recorded (any outcome).</summary>
        public long Handled { get; set; }

        /// <summary>Of those, surveys completed in full.</summary>
        public long Successful { get; set; }
    }

    public class AnalyticsOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
    }

    public class AnalyticsCampaignOption
    {
        public int Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
    }
}
