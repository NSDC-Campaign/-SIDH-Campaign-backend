namespace SIDH_Api.Integrations.Ozonetel
{
    /// <summary>
    /// Client for Ozonetel's CloudAgent bulk-data API. Adds candidate rows to an
    /// outbound campaign that already exists in the client's Ozonetel portal.
    /// </summary>
    public interface IOzonetelClient
    {
        /// <summary>True when an API key and username are configured.</summary>
        bool IsConfigured { get; }

        /// <summary>Rows per request (Ozonetel's documented maximum is 500).</summary>
        int BatchSize { get; }

        /// <summary>
        /// Pushes one batch (≤ BatchSize rows) into the named Ozonetel campaign.
        /// The API is asynchronous: success here means "queued", and the processed
        /// and failed counts arrive later on the callback URL.
        /// </summary>
        Task<OzonetelUploadResult> UploadBatchAsync(
            string ozonetelCampaignName,
            IReadOnlyList<OzonetelLead> leads,
            CancellationToken cancellationToken = default);
    }
}
