using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class ApitransactionLog
{
    public long ApiLogId { get; set; }

    public Guid CorrelationId { get; set; }

    public string? ApiName { get; set; }

    public string? HttpMethod { get; set; }

    public string? RequestUrl { get; set; }

    public int? StatusCode { get; set; }

    public DateTime RequestTime { get; set; }

    public DateTime? ResponseTime { get; set; }

    public int? DurationMs { get; set; }

    public bool IsSuccess { get; set; }
}
