namespace SIDH_Api.Integrations.Ozonetel
{
    /// <summary>
    /// Ozonetel CloudAgent API configuration (bound from the "Ozonetel" section).
    /// Credentials are supplied by the client's CloudAgent account — never hardcoded.
    /// </summary>
    public class OzonetelSettings
    {
        /// <summary>API host. Domestic India: https://in1-ccaas-api.ozonetel.com</summary>
        public string BaseUrl { get; set; } = "https://in1-ccaas-api.ozonetel.com";

        /// <summary>Bulk-upload endpoint path (their API carries auth in the body, not headers).</summary>
        public string BulkUploadPath { get; set; } =
            "/cloudAgentRestAPI/index.php/AddCampaignBulkDataV4/addBulkData/format/json";

        /// <summary>CloudAgent account API key.</summary>
        public string ApiKey { get; set; } = string.Empty;

        /// <summary>CloudAgent account username.</summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>
        /// Shared secret our upload-callback endpoint requires, appended to the
        /// callBackUrl we hand Ozonetel. Empty = callback accepted without a check.
        /// </summary>
        public string? CallbackSecret { get; set; }

        /// <summary>
        /// Publicly reachable base URL of THIS API, used to build the callBackUrl
        /// Ozonetel posts upload results to (e.g. https://sidh-api.azurewebsites.net).
        /// Empty = no callback requested; uploads stay "Queued".
        /// </summary>
        public string? CallbackBaseUrl { get; set; }

        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>Rows per request. Ozonetel's documented maximum is 500.</summary>
        public int BatchSize { get; set; } = 500;

        /// <summary>Requests per minute. Ozonetel's documented maximum is 5.</summary>
        public int RequestsPerMinute { get; set; } = 5;

        /// <summary>Checks for duplicate leads already in the Ozonetel campaign — makes a re-push safe.</summary>
        public bool CheckDuplicate { get; set; } = true;
    }
}
