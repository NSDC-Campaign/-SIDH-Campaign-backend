using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.WhatsApp;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Receives Tata Tele WhatsApp webhooks on one URL: status callbacks (sent, delivered, read, failed) update the
    /// WhatsApp log; candidates' replies are checked for an opt-out word (STOP), and those people are put on the WhatsApp
    /// do-not-contact list; account events (for example a template paused or rejected) are logged.
    ///
    /// Anonymous because Tata calls it server to server, and gated by a shared secret: set
    /// <c>TataWhatsApp:WebhookSecret</c> and add the same value as a custom header named X-Webhook-Token on the WhatsApp
    /// webhooks in the Tata Omni portal. If the portal cannot add a header, the secret may instead be put on the URL as
    /// ?token=... (it then appears in web server logs, so the header is preferred). Fails closed: with no secret configured
    /// every call is refused. A repeated callback is harmless: a message that reached failed, or read, is not changed again.
    /// </summary>
    [ApiController]
    [Route("api/webhooks/tata/whatsapp")]
    [AllowAnonymous]
    public class TataWhatsAppWebhookController : ControllerBase
    {
        private const string TokenHeader = "X-Webhook-Token";
        private const int MaxBodyBytes = 512 * 1024;

        private readonly IWhatsAppService _whatsAppService;
        private readonly TataWhatsAppSettings _settings;
        private readonly ILogger<TataWhatsAppWebhookController> _logger;

        public TataWhatsAppWebhookController(
            IWhatsAppService whatsAppService,
            IOptions<TataWhatsAppSettings> settings,
            ILogger<TataWhatsAppWebhookController> logger)
        {
            _whatsAppService = whatsAppService;
            _settings = settings.Value;
            _logger = logger;
        }

        [HttpPost]
        [RequestSizeLimit(MaxBodyBytes)]
        public async Task<IActionResult> Receive(CancellationToken cancellationToken)
        {
            if (!IsAuthorized())
            {
                return Unauthorized();
            }

            // Answer 200 once authorised, even if applying fails on our side, so Tata does not keep resending.
            try
            {
                string body = await ReadBodyAsync(cancellationToken);

                IReadOnlyList<DeliveryReportUpdate> updates = TataWhatsAppWebhookParser.ParseStatuses(body, out int unmatched);
                int applied = updates.Count > 0
                    ? await _whatsAppService.ApplyDeliveryReportsAsync(updates, cancellationToken)
                    : 0;
                if (unmatched > 0)
                {
                    // Messages sent outside this app (or before this build) carry no tracking value.
                    _logger.LogInformation("Tata Tele WhatsApp callback: {Unmatched} status(es) without our tracking value skipped.", unmatched);
                }

                IReadOnlyList<WhatsAppInboundReply> replies = TataWhatsAppWebhookParser.ParseReplies(body);
                List<WhatsAppInboundReply> optOuts = replies
                    .Where(r => r.Texts.Any(t => TataWhatsAppWebhookParser.IsOptOut(t, _settings.OptOutKeywords)))
                    .ToList();
                int optedOut = optOuts.Count > 0
                    ? await _whatsAppService.ApplyOptOutRepliesAsync(optOuts, cancellationToken)
                    : 0;

                foreach (string type in TataWhatsAppWebhookParser.ParseEventTypes(body))
                {
                    // Template and account events are not acted on here, but a paused or rejected template stops sends,
                    // so they are worth seeing in the log.
                    _logger.LogWarning("Tata Tele WhatsApp account event received: {EventType}.", type);
                }

                // The body is never logged: it carries numbers and what candidates wrote.
                _logger.LogInformation(
                    "Tata Tele WhatsApp webhook: {Statuses} status(es), {Applied} applied; {Replies} reply(ies), {OptOuts} opt-out(s) recorded.",
                    updates.Count, applied, replies.Count, optedOut);
                return Ok(new { statuses = updates.Count, applied, replies = replies.Count, optedOut });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Tata Tele WhatsApp webhook processing failed.");
                return Ok(new { statuses = 0, applied = 0, replies = 0, optedOut = 0 });
            }
        }

        private bool IsAuthorized()
        {
            string? secret = _settings.WebhookSecret;
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogWarning("Tata Tele WhatsApp webhook call rejected: TataWhatsApp:WebhookSecret is not configured.");
                return false;
            }

            string? presented = Request.Headers[TokenHeader].FirstOrDefault();
            if (string.IsNullOrEmpty(presented))
            {
                presented = Request.Query["token"].FirstOrDefault();
            }

            if (string.IsNullOrEmpty(presented))
            {
                _logger.LogWarning("Tata Tele WhatsApp webhook call rejected: no {Header} header or token.", TokenHeader);
                return false;
            }

            bool ok = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(secret));
            if (!ok)
            {
                _logger.LogWarning("Tata Tele WhatsApp webhook call rejected: invalid token.");
            }

            return ok;
        }

        private async Task<string> ReadBodyAsync(CancellationToken cancellationToken)
        {
            using var reader = new StreamReader(Request.Body, Encoding.UTF8);
            return await reader.ReadToEndAsync(cancellationToken);
        }
    }
}
