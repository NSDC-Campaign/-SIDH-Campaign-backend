using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class WhatsAppLog
{
    public long WhatsAppLogId { get; set; }

    public int CampaignId { get; set; }

    public string ReferenceId { get; set; } = null!;

    public string Token { get; set; } = null!;

    public string? MessageId { get; set; }

    public string? TemplateName { get; set; }

    public string? DeliveryStatus { get; set; }

    public DateTime? SentDate { get; set; }

    public DateTime? DeliveredDate { get; set; }

    public DateTime? ReadDate { get; set; }

    public string? ErrorMessage { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
