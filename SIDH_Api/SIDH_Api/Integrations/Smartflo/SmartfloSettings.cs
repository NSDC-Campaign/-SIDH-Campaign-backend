namespace SIDH_Api.Integrations.Smartflo
{
    /// <summary>
    /// Smartflo (Tata Tele Business) API configuration (bound from the "Smartflo" section). Credentials are never kept in
    /// the repository: set them as App Service settings (Smartflo__ApiToken, or Smartflo__Email and Smartflo__Password).
    ///
    /// The field names and paths below follow Smartflo's published reference, which leaves several details open (the
    /// response bodies are undocumented). They are settings, not constants, so a difference found on the first real
    /// account is fixed by changing a setting, not by a new build.
    /// </summary>
    public class SmartfloSettings
    {
        public string BaseUrl { get; set; } = "https://api-smartflo.tatateleservices.com";

        /// <summary>
        /// A portal API token (Smartflo portal > API Connect > API Tokens). Preferred: it can be limited to the scopes
        /// and the source address this application needs, and it is not the account password.
        /// </summary>
        public string? ApiToken { get; set; }

        /// <summary>Fallback: sign in with an account's e-mail and password to get a one-hour token, renewed when it expires.</summary>
        public string? Email { get; set; }

        public string? Password { get; set; }

        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>Leads per bulk request. Smartflo does not publish a maximum, so this starts modest.</summary>
        public int BatchSize { get; set; } = 200;

        /// <summary>Requests per second to stay under. Smartflo's limit is shared across the account (its trunk CPS).</summary>
        public double RequestsPerSecond { get; set; } = 2;

        /// <summary>
        /// Each SIDH campaign gets a lead list called this prefix plus its campaign number (e.g. SIDHC1153). Smartflo refuses
        /// list names with special characters (even "-" or "_"), so anything but letters and digits is dropped.
        /// </summary>
        public string ListNamePrefix { get; set; } = "SIDHC";

        /// <summary>What to do with a number already in the list: skip, overwrite or clone.</summary>
        public string DuplicateOption { get; set; } = "skip";

        /// <summary>
        /// When true (the default), each push also attaches its lead list to the dialer campaign chosen on the SIDH campaign:
        /// the campaign is read first, its existing lead lists are sent back with ours added (Smartflo's update takes the
        /// whole list), nothing else is sent, and the campaign is read again to confirm no other setting changed. Set false
        /// to attach lists by hand in the portal; the push result then says so.
        /// </summary>
        public bool AutoAttachList { get; set; } = true;

        /// <summary>
        /// The CUSTOM fields a new lead list is created with. Smartflo's built-in fields are field_0 to field_4 (phone, name,
        /// e-mail, address, company) and custom fields follow from field_5, in this order: ReferenceId = field_5,
        /// CandidateForm = field_6, AgentForm = field_7, SidhCampaign = field_8. Built-in names must not be repeated here,
        /// or Smartflo adds them again as custom fields and every value lands one column off (seen on a real account: the
        /// reference ID showed under a second "Name"). The fields are fixed when a list is created, so a list made before
        /// SidhCampaign was added keeps three fields; delete it in the portal and push again to recreate it.
        /// </summary>
        public string[] ListFields { get; set; } = { "ReferenceId", "CandidateForm", "AgentForm", "SidhCampaign" };

        public string PhoneField { get; set; } = "field_0";

        public string ReferenceField { get; set; } = "field_5";

        /// <summary>The candidate's form link code. Empty to stop sending it (nothing in Smartflo uses it yet).</summary>
        public string? CandidateUrlField { get; set; } = "field_6";

        /// <summary>
        /// False (the default): the two form link fields carry only the link codes, and the dialer campaign's Screen
        /// Pop-Up URL in the portal adds the site address (https://&lt;site&gt;/form/ followed by the AgentForm field).
        /// True: they carry whole links built from App:PublicBaseUrl. Leads already in a list keep what they were sent
        /// with, so after changing this, delete the SIDHC lists in the portal and push again.
        /// </summary>
        public bool SendFullFormLinks { get; set; }

        public string AgentUrlField { get; set; } = "field_7";

        /// <summary>
        /// The SIDH campaign number, so a call event names the SIDH campaign exactly even when several SIDH campaigns feed
        /// the same dialer campaign. Empty to stop sending it (for lists created without the field).
        /// </summary>
        public string? CampaignField { get; set; } = "field_8";

        // Dispositions, by name or code as set up in the Smartflo portal (Dispositions). Matching ignores case. Values
        // given in configuration are added to these.

        /// <summary>The agent reached someone else: the candidate is flagged and left out of every channel.</summary>
        public string[] WrongNumberDispositions { get; set; } = { "Wrong Number", "WNu" };

        /// <summary>The number does not exist: the candidate is flagged and left out of every channel.</summary>
        public string[] InvalidNumberDispositions { get; set; } = { "Invalid Num", "Invalid Number", "INNUM" };

        /// <summary>The agent spoke to the candidate, so the number is right: an active flag on them is cleared.</summary>
        public string[] NumberWorksDispositions { get; set; } =
            { "Answered", "ANS", "INTRESTED", "Interested", "FqEEF", "Call Back Later", "CBLN" };

        /// <summary>Shared secret the Smartflo webhook must send in the X-Webhook-Token header (set it under the webhook's Headers).</summary>
        public string? WebhookSecret { get; set; }

        public string LoginPath { get; set; } = "/v1/auth/login";

        public string ListPath { get; set; } = "/v1/broadcast/list";

        public string ListsPath { get; set; } = "/v1/broadcast/lists";

        /// <summary>{0} is the lead list id.</summary>
        public string BulkLeadsPath { get; set; } = "/v1/broadcast/leads/{0}";

        /// <summary>Lists the dialer campaigns created in the portal ("Fetch dialer campaign details").</summary>
        public string DialerCampaignsPath { get; set; } = "/v1/dialer/campaign";

        /// <summary>{0} is the dialer campaign id.</summary>
        public string DialerCampaignPath { get; set; } = "/v1/dialer/campaign/{0}";

        public bool HasCredentials =>
            !string.IsNullOrWhiteSpace(ApiToken)
            || (!string.IsNullOrWhiteSpace(Email) && !string.IsNullOrWhiteSpace(Password));
    }
}
