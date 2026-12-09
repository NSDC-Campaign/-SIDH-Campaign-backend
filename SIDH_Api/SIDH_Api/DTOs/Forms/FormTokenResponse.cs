namespace SIDH_Api.DTOs.Forms
{
    /// <summary>Returned to the candidate app after a valid token — tells it which HTML to load.</summary>
    public class FormTokenResponse
    {
        public int CampaignId { get; set; }

        public string CampaignName { get; set; } = string.Empty;

        public int FormId { get; set; }

        public string FormName { get; set; } = string.Empty;

        public string HtmlFile { get; set; } = string.Empty;

        /// <summary>Language the candidate's message was sent in (drives the form's initial language). Null = default.</summary>
        public string? Language { get; set; }

        /// <summary>True when this token's form has already been submitted — the app shows a thank-you instead of the form.</summary>
        public bool AlreadySubmitted { get; set; }

        /// <summary>True when this is the agent variant of the link (a call-centre agent fills the form during a call). Decided by the server from the sealed link.</summary>
        public bool IsAgentLink { get; set; }

        /// <summary>
        /// Known candidate values (resolved live from SIDH, never stored), keyed by
        /// form field name — the app pre-fills matching fields. Excludes phone number.
        /// </summary>
        public Dictionary<string, string> Prefill { get; set; } = new();
    }
}
