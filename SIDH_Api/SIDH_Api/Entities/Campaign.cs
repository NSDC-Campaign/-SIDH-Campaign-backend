using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class Campaign
{
    public int CampaignId { get; set; }

    public string CampaignName { get; set; } = null!;

    public string Channel { get; set; } = null!;

    public string Status { get; set; } = null!;

    public int? CreatedBy { get; set; }

    public DateTime CreatedDate { get; set; }

    /// <summary>The form this campaign presents to candidates (references Forms.FormId).</summary>
    public int? FormId { get; set; }

    /// <summary>The SMS template used to personalise messages (references SMSTemplateMaster.TemplateId).</summary>
    public int? SmsTemplateId { get; set; }

    /// <summary>
    /// The campaign in the outbound dialer (Smartflo dialer campaign ID) that receives
    /// this campaign's candidates. Null = not set, so it cannot be pushed to the dialer.
    /// </summary>
    public string? DialerCampaignName { get; set; }

    /// <summary>
    /// The campaign this one follows up (references Campaigns.CampaignId), as picked
    /// by the operator. Null = a standalone campaign. This records provenance; the
    /// audience itself is resolved across the whole series via <see cref="RootCampaignId"/>,
    /// so following up the first or the latest campaign of a series is equivalent.
    /// </summary>
    public int? SourceCampaignId { get; set; }

    /// <summary>
    /// Head of the follow-up series this campaign belongs to. A standalone campaign
    /// is its own root; a follow-up inherits its source's root. Every campaign
    /// sharing a root forms one series, over which "contacted" and "responded" are
    /// accumulated.
    /// </summary>
    public int? RootCampaignId { get; set; }

    /// <summary>
    /// Who in the series this campaign targets: All, NonResponders (candidates with
    /// no submission anywhere in the series) or Responders. Null = All.
    /// </summary>
    public string? AudienceMode { get; set; }

    /// <summary>
    /// Whether candidates that appeared in SIDH after the series began — and so were
    /// never contacted by an earlier campaign — are swept into this one.
    /// </summary>
    public bool IncludeNewCandidates { get; set; }

    /// <summary>Why this campaign may contact people: Consent, LegitimateUse, LegalObligation or NotStated (Scripts/2026-10-22_CampaignLawfulBasis.sql).</summary>
    public string LawfulBasis { get; set; } = "NotStated";

    /// <summary>Service (the programme's own messages) or Marketing (promotion, which needs Consent as its basis).</summary>
    public string MessageClass { get; set; } = "Service";

    /// <summary>One plain sentence on what the campaign is for.</summary>
    public string? Purpose { get; set; }

    public virtual ICollection<CampaignRecipient> CampaignRecipients { get; set; } = new List<CampaignRecipient>();

    public virtual ICollection<DialerUpload> DialerUploads { get; set; } = new List<DialerUpload>();

    public virtual ICollection<CampaignState> CampaignStates { get; set; } = new List<CampaignState>();

    public virtual ICollection<CampaignLanguage> CampaignLanguages { get; set; } = new List<CampaignLanguage>();

    /// <summary>SMS only: the template of each language it is sent in. <see cref="SmsTemplateId"/> is then the first of them.</summary>
    public virtual ICollection<CampaignSmsTemplate> CampaignSmsTemplates { get; set; } = new List<CampaignSmsTemplate>();

    public virtual User? CreatedByNavigation { get; set; }

    /// <summary>The campaign named by <see cref="SourceCampaignId"/>.</summary>
    public virtual Campaign? SourceCampaign { get; set; }

    public virtual Form? Form { get; set; }

    public virtual SmsTemplateMaster? SmsTemplate { get; set; }

    public virtual ICollection<FormResponse> FormResponses { get; set; } = new List<FormResponse>();

    public virtual ICollection<Ivrslog> Ivrslogs { get; set; } = new List<Ivrslog>();

    public virtual ICollection<Smslog> Smslogs { get; set; } = new List<Smslog>();

    public virtual ICollection<WhatsAppLog> WhatsAppLogs { get; set; } = new List<WhatsAppLog>();
}
