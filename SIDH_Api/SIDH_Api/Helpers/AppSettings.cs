namespace SIDH_Api.Helpers
{
    /// <summary>General application settings (bound from the "App" section).</summary>
    public class AppSettings
    {
        /// <summary>Public base URL of the candidate SPA, used to build {{FormLink}} (e.g. https://domain).</summary>
        public string? PublicBaseUrl { get; set; }

        /// <summary>Base64-encoded 32-byte AES key for encrypting per-candidate form-link payloads.</summary>
        public string? LinkEncryptionKey { get; set; }
    }
}
