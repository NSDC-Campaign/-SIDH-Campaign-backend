using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Receives Tata Tele SMS delivery callbacks (delivered, failed) and updates the SMS log. Anonymous because Tata calls
    /// it server to server, and gated by a shared secret: set <c>TataSms:WebhookSecret</c> and add the same value as a
    /// custom header named X-Webhook-Token on the SMS webhook in the Tata Omni portal. Fails closed: with no secret
    /// configured every call is refused. Tata does not retry a failed callback and may send one twice; a repeat is ignored
    /// because a message that already reached delivered or failed is never changed again.
    /// </summary>
    [ApiController]
    [Route("api/webhooks/tata/sms")]
    [AllowAnonymous]
    public class TataSmsWebhookController : ControllerBase
    {
        private const string TokenHeader = "X-Webhook-Token";
        private const int MaxBodyBytes = 256 * 1024;

        private readonly ISmsService _smsService;
        private readonly TataSmsSettings _settings;
        private readonly ILogger<TataSmsWebhookController> _logger;

        public TataSmsWebhookController(ISmsService smsService, IOptions<TataSmsSettings> settings, ILogger<TataSmsWebhookController> logger)
        {
            _smsService = smsService;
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

            // Answer 200 once authorised, even if applying fails on our side: Tata does not retry anyway.
            try
            {
                string body = await ReadBodyAsync(cancellationToken);
                IReadOnlyList<DeliveryReportUpdate> updates = TataSmsWebhookParser.Parse(body);
                if (updates.Count == 0)
                {
                    // The body is not logged: it carries the recipient's number.
                    _logger.LogWarning("Tata Tele SMS callback had nothing to apply ({Length} characters).", body.Length);
                    return Ok(new { received = 0, applied = 0 });
                }

                int applied = await _smsService.ApplyDeliveryReportsAsync(updates, cancellationToken);
                _logger.LogInformation("Tata Tele SMS callback: parsed {Parsed}, applied {Applied}.", updates.Count, applied);
                return Ok(new { received = updates.Count, applied });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Tata Tele SMS callback processing failed.");
                return Ok(new { received = 0, applied = 0 });
            }
        }

        private bool IsAuthorized()
        {
            string? secret = _settings.WebhookSecret;
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogWarning("Tata Tele SMS webhook call rejected: TataSms:WebhookSecret is not configured.");
                return false;
            }

            string? presented = Request.Headers[TokenHeader].FirstOrDefault();
            if (string.IsNullOrEmpty(presented))
            {
                _logger.LogWarning("Tata Tele SMS webhook call rejected: missing {Header} header.", TokenHeader);
                return false;
            }

            bool ok = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(secret));
            if (!ok)
            {
                _logger.LogWarning("Tata Tele SMS webhook call rejected: invalid token.");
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
