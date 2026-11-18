namespace SIDH_Api.Integrations.Email
{
    /// <summary>Sends transactional e-mail (password-reset links) to platform operators.</summary>
    public interface IEmailSender
    {
        /// <summary>True when host, credentials and sender mailbox are all configured.</summary>
        bool IsConfigured { get; }

        /// <summary>
        /// Sends one HTML message. Returns false instead of throwing when the message
        /// could not be handed to the mail service; the reason is logged.
        /// </summary>
        Task<bool> SendAsync(string toAddress, string subject, string htmlBody, CancellationToken cancellationToken = default);
    }
}
