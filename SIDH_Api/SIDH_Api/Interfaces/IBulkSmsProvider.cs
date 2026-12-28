namespace SIDH_Api.Interfaces
{
    /// <summary>The approved template a file is sent with: Tata Tele's form of the text ($1, $2) and its DLT template ID.</summary>
    public sealed record BulkSmsTemplate(string DltTemplateId, string Text, string Language);

    public enum BulkSmsOutcome
    {
        /// <summary>The gateway took the file and gave it an ID.</summary>
        Accepted,

        /// <summary>Certainly not sent: refused, or never reached the gateway. Safe to send again once the cause is fixed.</summary>
        NotSent,

        /// <summary>No clear answer, so it may have been sent. Must never be sent again without someone checking.</summary>
        Unknown,
    }

    public sealed record BulkSmsResult(BulkSmsOutcome Outcome, string? ProviderCampaignId = null, string? Error = null);

    /// <summary>
    /// An SMS gateway that takes an Excel file of people (built by SmsFileWriter) instead of one message at a time. When
    /// the active gateway is one of these, a campaign's background send goes out as files.
    /// </summary>
    public interface IBulkSmsProvider : ISmsProvider
    {
        int PeoplePerFile { get; }

        /// <summary>States with fewer people than this share a file with others of the same language.</summary>
        int SmallStatePeople { get; }

        long MaxFileBytes { get; }

        /// <summary>The longest one upload can take, answer included.</summary>
        TimeSpan UploadTimeout { get; }

        /// <summary>What still has to be set up before anything can be sent, in plain words; null when ready. Makes no call.</summary>
        string? SetupProblem { get; }

        /// <summary>
        /// Checks the template with the gateway before a send and returns it with the gateway's own exact text. A problem
        /// (not approved, text different, gateway not reachable) comes back as <c>Error</c>; nothing has been sent then.
        /// </summary>
        Task<(BulkSmsTemplate? Template, string? Error)> CheckTemplateAsync(BulkSmsTemplate template, CancellationToken cancellationToken = default);

        /// <summary>
        /// Uploads one file, once. It is never tried again after the gateway may have received it; only a refused login
        /// token leads to a second try, because the gateway did not accept anything then.
        /// </summary>
        Task<BulkSmsResult> SendFileAsync(BulkSmsTemplate template, byte[] file, string fileName, CancellationToken cancellationToken = default);
    }
}
