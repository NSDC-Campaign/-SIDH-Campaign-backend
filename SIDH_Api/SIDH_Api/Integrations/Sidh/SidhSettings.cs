namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>Configuration for the external SIDH candidate directory (bound from "Sidh").</summary>
    public class SidhSettings
    {
        /// <summary>Base URL of the SIDH REST API. When empty, the dev stub service is used.</summary>
        public string? BaseUrl { get; set; }

        /// <summary>Relative path of the candidate list endpoint (default "users").</summary>
        public string UsersPath { get; set; } = "users";

        public string? ApiKey { get; set; }

        public int TimeoutSeconds { get; set; } = 10;

        /// <summary>
        /// Seconds to cache the candidate list, so a single campaign send does not
        /// re-fetch the whole list once per recipient. Set to 0 to disable caching.
        /// </summary>
        public int CacheSeconds { get; set; } = 30;
    }
}
