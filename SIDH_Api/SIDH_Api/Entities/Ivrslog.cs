using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class Ivrslog
{
    public long IvrslogId { get; set; }

    public int CampaignId { get; set; }

    public string ReferenceId { get; set; } = null!;

    public string Token { get; set; } = null!;

    public string? CallId { get; set; }

    public string? CallStatus { get; set; }

    public int? DurationSeconds { get; set; }

    public string? RecordingUrl { get; set; }

    public DateTime? StartedOn { get; set; }

    public DateTime? EndedOn { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
