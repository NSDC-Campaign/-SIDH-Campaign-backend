namespace SIDH_Api.DTOs.Webhooks
{
    /// <summary>
    /// Ozonetel's asynchronous bulk-upload result, parsed from their callback.
    /// Their payload nests these fields under "data".
    /// </summary>
    public sealed class OzonetelUploadCallback
    {
        /// <summary>Matches OzonetelUpload.TransactionId from the original push.</summary>
        public required string TransactionId { get; init; }

        /// <summary>Ozonetel's reported status, e.g. "Success".</summary>
        public string? Status { get; init; }

        public string? Message { get; init; }

        public int? TotalUploaded { get; init; }

        public int? NumbersProcessed { get; init; }

        public int? NumbersNotProcessed { get; init; }

        /// <summary>Pre-signed URL of the failed-rows file (valid ~24h).</summary>
        public string? FailedFilePath { get; init; }
    }
}
