namespace SIDH_Api.Integrations.Email
{
    /// <summary>
    /// Outgoing e-mail configuration (bound from the "Email" section). Mail is sent
    /// from a Zoho Mail mailbox over authenticated SMTP.
    /// Keep Password out of appsettings.json; set it as the App Service setting
    /// Email__Password (or in Key Vault).
    /// </summary>
    public class EmailSettings
    {
        /// <summary>
        /// Zoho SMTP host for the data centre the account lives in:
        /// smtp.zoho.in (India, zoho.in accounts), smtp.zoho.com (US), smtp.zoho.eu (EU).
        /// Organisation mailboxes on a custom domain use smtppro.zoho.in / smtppro.zoho.com.
        /// </summary>
        public string Host { get; set; } = "smtp.zoho.in";

        /// <summary>465 = SSL on connect; 587 = STARTTLS. Both are always encrypted.</summary>
        public int Port { get; set; } = 465;

        /// <summary>Zoho login, normally the full mailbox address.</summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>
        /// Zoho application-specific password (required when two-factor authentication
        /// is on, and recommended regardless so the account password is never stored).
        /// </summary>
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// From address. Zoho only relays mail whose From is the authenticated mailbox
        /// or one of its verified aliases.
        /// </summary>
        public string SenderAddress { get; set; } = string.Empty;

        /// <summary>Display name shown to recipients.</summary>
        public string SenderName { get; set; } = "SIDH Campaign";

        public int TimeoutSeconds { get; set; } = 15;
    }
}
