namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// The candidate list is not in memory yet: it is being read after the API started (lakhs of rows take a minute or
    /// two), or the last read failed. Requests are answered at once with this (HTTP 503) instead of waiting for the read.
    /// </summary>
    public sealed class CandidatesLoadingException : Exception
    {
        public const string LoadingMessage = "The candidate list is still loading after a restart. Try again in a minute or two.";
        public const string FailedMessage = "The candidate list could not be read from the database. Try again in a minute.";

        public CandidatesLoadingException(bool readFailed = false)
            : base(readFailed ? FailedMessage : LoadingMessage)
        {
            ReadFailed = readFailed;
        }

        public bool ReadFailed { get; }
    }
}
