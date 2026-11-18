namespace SIDH_Api.DTOs.Dashboard
{
    /// <summary>
    /// A single label/value pair — the atomic unit of the chart-ready payloads
    /// returned by the dashboard endpoints. A list of these maps directly onto a
    /// bar, pie/doughnut, or line chart series (label = category/x-axis,
    /// value = magnitude/y-axis).
    /// </summary>
    public class ChartPoint
    {
        public string Label { get; set; } = string.Empty;

        public long Value { get; set; }
    }
}
