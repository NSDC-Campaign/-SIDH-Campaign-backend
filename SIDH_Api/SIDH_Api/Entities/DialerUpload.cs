using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>
/// One batch of a campaign's candidates pushed to the call dialer (Tata Smartflo).
/// The dialer answers each upload at once, so a row is "Completed" or "Failed" when written ("Queued" appears only on
/// old rows from the earlier dialer, which reported back later). Stores no candidate PII. Table renamed from
/// OzonetelUploads on 2026-12-09.
/// </summary>
public partial class DialerUpload
{
    public long UploadId { get; set; }

    public int CampaignId { get; set; }

    /// <summary>The dialer-side campaign this batch was pushed into.</summary>
    public string DialerCampaignName { get; set; } = null!;

    /// <summary>The dialer's id for the batch (Smartflo's batch id).</summary>
    public string? TransactionId { get; set; }

    /// <summary>Queued / Completed / Failed.</summary>
    public string Status { get; set; } = null!;

    /// <summary>Rows we submitted in this batch.</summary>
    public int TotalRows { get; set; }

    public int? NumbersProcessed { get; set; }

    public int? NumbersNotProcessed { get; set; }

    /// <summary>Link to the dialer's failed-rows file, when it gives one.</summary>
    public string? FailedFilePath { get; set; }

    /// <summary>Provider or transport error, when the push or processing failed.</summary>
    public string? ErrorMessage { get; set; }

    public DateTime CreatedDate { get; set; }

    public DateTime? CompletedDate { get; set; }

    public int? CreatedBy { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
