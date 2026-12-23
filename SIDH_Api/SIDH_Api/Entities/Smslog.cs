using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class Smslog
{
    public long SmslogId { get; set; }

    public int CampaignId { get; set; }

    public string ReferenceId { get; set; } = null!;

    public string Token { get; set; } = null!;

    public string? MessageId { get; set; }

    public string? DeliveryStatus { get; set; }

    public DateTime? SentDate { get; set; }

    public DateTime? DeliveredDate { get; set; }

    public string? ErrorMessage { get; set; }

    /// <summary>The file this SMS was in (CampaignSmsFiles), when it was sent by file. MessageId is then the file's ID at Tata Tele.</summary>
    public int? CampaignSmsFileId { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
