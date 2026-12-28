namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Tata Tele bulk SMS by file (bound from the "TataBulkSms" section). Selected when Sms:Provider (or the active SMS
    /// CommunicationProvider row) is "TataBulk". The client ID and secret are never kept in the repository or the
    /// database: set them as App Service settings (TataBulkSms__ClientId, TataBulkSms__Secret), normally Key Vault
    /// references.
    /// </summary>
    public class TataBulkSmsSettings
    {
        public string BaseUrl { get; set; } = "https://ttbssmsgw.tatatel.co.in";

        public string? ClientId { get; set; }

        public string? Secret { get; set; }

        /// <summary>The DLT sender header, e.g. PMKVY.</summary>
        public string? SenderAddr { get; set; }

        /// <summary>The DLT principal entity (PE) ID.</summary>
        public string? PeId { get; set; }

        /// <summary>Most people in one file. Each file becomes one campaign on the Tata Tele portal.</summary>
        public int PeoplePerFile { get; set; } = 150_000;

        /// <summary>
        /// States with fewer people than this share a file with others of the same language; bigger ones get their own.
        /// </summary>
        public int SmallStatePeople { get; set; } = 10_000;

        /// <summary>A new file starts at this size even with fewer people. Tata Tele's limit is 5 MB.</summary>
        public double MaxFileMegabytes { get; set; } = 4.5;

        /// <summary>How long to wait for the answer to an upload. After this the file is Unconfirmed, never sent again by itself.</summary>
        public int UploadTimeoutSeconds { get; set; } = 300;

        /// <summary>For the login and the template list.</summary>
        public int TimeoutSeconds { get; set; } = 30;

        public int EffectivePeoplePerFile => Math.Clamp(PeoplePerFile, 1, 1_000_000);

        public int EffectiveSmallStatePeople => Math.Clamp(SmallStatePeople, 0, 1_000_000);

        /// <summary>Kept under Tata Tele's 5 MB whatever is configured.</summary>
        public long EffectiveMaxFileBytes => (long)(Math.Clamp(MaxFileMegabytes, 0.1, 4.6) * 1024 * 1024);

        public TimeSpan UploadTimeout => TimeSpan.FromSeconds(Math.Clamp(UploadTimeoutSeconds, 30, 1200));

        public TimeSpan CallTimeout => TimeSpan.FromSeconds(Math.Clamp(TimeoutSeconds, 5, 120));

        /// <summary>The first setting still missing, in plain words; null when all are there.</summary>
        public string? Missing()
        {
            string? name = string.IsNullOrWhiteSpace(ClientId) ? "TataBulkSms__ClientId"
                : string.IsNullOrWhiteSpace(Secret) ? "TataBulkSms__Secret"
                : string.IsNullOrWhiteSpace(SenderAddr) ? "TataBulkSms__SenderAddr"
                : string.IsNullOrWhiteSpace(PeId) ? "TataBulkSms__PeId"
                : null;
            return name is null ? null : $"Tata Tele SMS is not set up: the App Service setting {name} is missing.";
        }
    }
}
