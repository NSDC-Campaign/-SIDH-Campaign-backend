namespace SIDH_Api.Entities;

/// <summary>
/// One Excel file of a background SMS send (Scripts/2026-12-23_BulkSmsFiles.sql). Each file is uploaded once and becomes
/// one campaign on the Tata Tele portal. The file itself is built in memory and never kept: this row holds counts, the
/// template used and Tata Tele's ID, never names, numbers or links.
/// </summary>
public partial class CampaignSmsFile
{
    public int CampaignSmsFileId { get; set; }

    public int CampaignRunId { get; set; }

    /// <summary>1, 2, 3... within the send.</summary>
    public int FileNumber { get; set; }

    /// <summary>Preparing, Submitted, Unconfirmed or Failed. See SmsFileStatus.</summary>
    public string Status { get; set; } = null!;

    public int PeopleCount { get; set; }

    public int? FileSizeBytes { get; set; }

    public string Language { get; set; } = null!;

    public string DltTemplateId { get; set; } = null!;

    /// <summary>Tata Tele's ID for this upload; null until it accepts the file.</summary>
    public string? ProviderCampaignId { get; set; }

    public string? ErrorMessage { get; set; }

    public DateTime CreatedDate { get; set; }

    /// <summary>
    /// Saved just before the upload starts, together with the people in the file. A file with this set and no answer
    /// (the server stopped meanwhile) is Unconfirmed: it may have been sent, so it is never sent again by itself.
    /// </summary>
    public DateTime? UploadStartedDate { get; set; }

    public DateTime? SubmittedDate { get; set; }

    /// <summary>Who checked an Unconfirmed file on the Tata Tele portal and chose "Sent" or "Send again".</summary>
    public int? ResolvedBy { get; set; }

    public DateTime? ResolvedDate { get; set; }

    public virtual CampaignRun CampaignRun { get; set; } = null!;
}
