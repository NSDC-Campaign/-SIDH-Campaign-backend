using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>The SMS template of one language of a campaign.</summary>
    public class CampaignSmsTemplateChoice
    {
        [Required]
        [StringLength(10)]
        public string Language { get; set; } = null!;

        public int TemplateId { get; set; }
    }

    public class CreateCampaignRequest : ICampaignSeriesRequest
    {
        [Required]
        [StringLength(200, MinimumLength = 1)]
        public string CampaignName { get; set; } = null!;

        /// <summary>Channel a new campaign runs on — SMS or WhatsApp (validated server-side).</summary>
        [Required]
        [StringLength(30)]
        public string Channel { get; set; } = null!;

        /// <summary>
        /// The form this campaign presents to candidates (references an existing Form).
        /// Mandatory: every campaign, on either channel, exists to deliver a form link.
        /// </summary>
        [Required(ErrorMessage = "A form must be selected for the campaign.")]
        public int? FormId { get; set; }

        /// <summary>The SMS template used to personalise messages (references SMSTemplateMaster).</summary>
        public int? SmsTemplateId { get; set; }

        /// <summary>
        /// SMS only: the template for each language the campaign needs. By language, that is each of LanguageCodes; by
        /// state, each language of the chosen states.
        /// </summary>
        public List<CampaignSmsTemplateChoice>? SmsTemplates { get; set; }

        /// <summary>States this campaign targets; only candidates in these states receive messages.</summary>
        public List<int>? StateIds { get; set; }

        /// <summary>
        /// Languages this campaign targets ("hi", "bn"): only candidates whose language (their preferred language, else
        /// their state's) is one of these receive messages. Empty = any language.
        /// </summary>
        public List<string>? LanguageCodes { get; set; }

        /// <summary>The dialer-side campaign (Smartflo dialer campaign ID) that receives this campaign's candidates.</summary>
        [StringLength(200)]
        public string? DialerCampaignName { get; set; }

        /// <inheritdoc />
        public int? SourceCampaignId { get; set; }

        /// <inheritdoc />
        [StringLength(20)]
        public string? AudienceMode { get; set; }

        /// <inheritdoc />
        public bool IncludeNewCandidates { get; set; } = true;

        /// <summary>Why this campaign may contact people: Consent, LegitimateUse, LegalObligation or NotStated. Omitted = unchanged (NotStated for a new campaign).</summary>
        [StringLength(30)]
        public string? LawfulBasis { get; set; }

        /// <summary>Service (default) or Marketing. Marketing needs LawfulBasis = Consent.</summary>
        [StringLength(20)]
        public string? MessageClass { get; set; }

        /// <summary>One plain sentence on what the campaign is for.</summary>
        [StringLength(300)]
        public string? Purpose { get; set; }
    }
}
