namespace SIDH_Api.Helpers
{
    /// <summary>General application settings (bound from the "App" section).</summary>
    public class AppSettings
    {
        /// <summary>Public base URL of the candidate SPA, used to build {{FormLink}} (e.g. https://domain).</summary>
        public string? PublicBaseUrl { get; set; }

        /// <summary>
        /// The start of the short form link sent in SMS, e.g. "nsdcpmkvy4.in/f/" (no https://, to save characters).
        /// Empty: SMS carry {PublicBaseUrl}/form/{code}. Set it only once that address opens the site and is
        /// whitelisted on DLT exactly as written here.
        /// </summary>
        public string? ShortLinkBase { get; set; }

        /// <summary>Base64-encoded 32-byte AES key for encrypting per-candidate form-link payloads.</summary>
        public string? LinkEncryptionKey { get; set; }
    }
}
