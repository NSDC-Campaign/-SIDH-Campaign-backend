namespace SIDH_Api.Entities;

/// <summary>
/// The SMS template a campaign sends in one language (Scripts/2026-12-23_BulkSmsFiles.sql). One row per language, so a
/// campaign can send in several: each person gets the one of their language.
/// </summary>
public partial class CampaignSmsTemplate
{
    public int CampaignId { get; set; }

    /// <summary>"hi", "en".</summary>
    public string Language { get; set; } = null!;

    public int TemplateId { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;

    public virtual SmsTemplateMaster Template { get; set; } = null!;
}
