using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class AuditLog
{
    public long AuditId { get; set; }

    public int? UserId { get; set; }

    public string? Action { get; set; }

    public string? EntityName { get; set; }

    public string? EntityId { get; set; }

    public DateTime CreatedDate { get; set; }

    /// <summary>
    /// Where the action came from. Full for signed-in staff and security events; truncated to the
    /// network for candidate-facing events. Null on rows written before this was recorded.
    /// </summary>
    public string? IpAddress { get; set; }

    /// <summary>A coarse "browser/OS/device" summary, never the raw header.</summary>
    public string? UserAgent { get; set; }

    /// <summary>Short non-personal context for the event. Never candidate data.</summary>
    public string? Detail { get; set; }
}
