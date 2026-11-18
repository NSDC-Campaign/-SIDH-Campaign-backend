using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace SIDH_Api.Integrations.Email
{
    /// <summary>
    /// Sends mail from a Zoho Mail mailbox over authenticated SMTP using MailKit
    /// (System.Net.Mail.SmtpClient is not recommended for new development).
    ///
    /// The connection is always encrypted: port 465 uses SSL on connect, any other
    /// port requires STARTTLS, so credentials and reset links never cross the wire
    /// in clear text.
    ///
    /// Recipient addresses and message bodies are never logged: the body carries a
    /// live password-reset link.
    /// </summary>
    public class ZohoSmtpEmailSender : IEmailSender
    {
        private readonly EmailSettings _settings;
        private readonly ILogger<ZohoSmtpEmailSender> _logger;

        public ZohoSmtpEmailSender(IOptions<EmailSettings> settings, ILogger<ZohoSmtpEmailSender> logger)
        {
            _settings = settings.Value;
            _logger = logger;
        }

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(_settings.Host) &&
            !string.IsNullOrWhiteSpace(_settings.UserName) &&
            !string.IsNullOrWhiteSpace(_settings.Password) &&
            !string.IsNullOrWhiteSpace(_settings.SenderAddress);

        public async Task<bool> SendAsync(
            string toAddress,
            string subject,
            string htmlBody,
            CancellationToken cancellationToken = default)
        {
            if (!IsConfigured)
            {
                _logger.LogWarning("E-mail not sent: Email:Host/UserName/Password/SenderAddress are not configured.");
                return false;
            }

            var message = new MimeMessage();
            message.From.Add(new MailboxAddress(_settings.SenderName, _settings.SenderAddress));
            message.To.Add(MailboxAddress.Parse(toAddress));
            message.Subject = subject;
            message.Body = new BodyBuilder { HtmlBody = htmlBody }.ToMessageBody();

            SecureSocketOptions security = _settings.Port == 465
                ? SecureSocketOptions.SslOnConnect
                : SecureSocketOptions.StartTls;

            using var client = new SmtpClient
            {
                Timeout = (_settings.TimeoutSeconds > 0 ? _settings.TimeoutSeconds : 15) * 1000,
            };

            try
            {
                await client.ConnectAsync(_settings.Host, _settings.Port, security, cancellationToken);
                await client.AuthenticateAsync(_settings.UserName, _settings.Password, cancellationToken);
                await client.SendAsync(message, cancellationToken);
                await client.DisconnectAsync(true, cancellationToken);
                return true;
            }
            catch (AuthenticationException ex)
            {
                // Usually a wrong or revoked app-specific password, or SMTP access
                // disabled for the mailbox in the Zoho admin console.
                _logger.LogError(ex, "Zoho SMTP authentication failed for the sender mailbox.");
                return false;
            }
            catch (Exception ex) when (ex is SmtpCommandException or SmtpProtocolException
                                           or ServiceNotConnectedException or IOException
                                           or OperationCanceledException or System.Net.Sockets.SocketException
                                           or SslHandshakeException)
            {
                _logger.LogError(ex, "Zoho SMTP send failed ({Host}:{Port}).", _settings.Host, _settings.Port);
                return false;
            }
        }
    }
}
