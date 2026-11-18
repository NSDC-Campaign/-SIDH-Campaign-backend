using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>
/// One bulk-data push of a campaign's candidates to an Ozonetel outbound campaign.
/// Ozonetel's upload API is asynchronous: the push returns a TransactionId
/// immediately and the processed/failed counts arrive later on our callback, so a
/// row starts as "Queued" and is completed by the webhook. Stores no candidate PII.
/// </summary>
public partial class OzonetelUpload
{
    public long UploadId { get; set; }

    public int CampaignId { get; set; }

    /// <summary>The Ozonetel-side outbound campaign this batch was pushed into.</summary>
    public string OzonetelCampaignName { get; set; } = null!;

    /// <summary>Ozonetel's transaction id for the batch — the key their callback reports against.</summary>
    public string? TransactionId { get; set; }

    /// <summary>Queued / Completed / Failed.</summary>
    public string Status { get; set; } = null!;

    /// <summary>Rows we submitted in this batch.</summary>
    public int TotalRows { get; set; }

    public int? NumbersProcessed { get; set; }

    public int? NumbersNotProcessed { get; set; }

    /// <summary>Pre-signed URL of Ozonetel's failed-rows file (valid ~24h), when reported.</summary>
    public string? FailedFilePath { get; set; }

    /// <summary>Provider or transport error, when the push or processing failed.</summary>
    public string? ErrorMessage { get; set; }

    public DateTime CreatedDate { get; set; }

    public DateTime? CompletedDate { get; set; }

    public int? CreatedBy { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
