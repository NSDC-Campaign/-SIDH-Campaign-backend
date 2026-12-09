namespace SIDH_Api.Entities;

/// <summary>Join row: a language targeted by a campaign (a campaign can target many). Codes as in Languages ("hi", "bn").</summary>
public partial class CampaignLanguage
{
    public int CampaignId { get; set; }

    public string LanguageCode { get; set; } = null!;

    public virtual Campaign Campaign { get; set; } = null!;
}
