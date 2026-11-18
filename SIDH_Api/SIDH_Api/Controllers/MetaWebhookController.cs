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
    /// Receives Meta WhatsApp Cloud API webhook calls and reconciles the stored
    /// WhatsApp logs with real delivery status (sent/delivered/read/failed) — the
    /// Cloud API has no "check status by id" call, so this webhook is the only way
    /// to learn what happened to a message after it was accepted at send time.
    ///
    /// Setup: in the Meta App dashboard → WhatsApp → Configuration → Webhook, set
    /// the callback URL to this endpoint and the "Verify token" to the same value
    /// configured as MetaWhatsApp:VerifyToken, then subscribe to the "messages"
    /// field. Meta first calls GET here once to verify ownership, then POSTs status
    /// updates as they happen.
    /// </summary>
    [ApiController]
    [Route("api/webhooks/meta/whatsapp")]
    [AllowAnonymous]
    public class MetaWebhookController : ControllerBase
    {
        private readonly IWhatsAppService _whatsAppService;
        private readonly MetaWhatsAppSettings _settings;
        private readonly ILogger<MetaWebhookController> _logger;

        public MetaWebhookController(
            IWhatsAppService whatsAppService,
            IOptions<MetaWhatsAppSettings> settings,
            ILogger<MetaWebhookController> logger)
        {
            _whatsAppService = whatsAppService;
            _settings = settings.Value;
            _logger = logger;
        }

        /// <summary>One-time subscription handshake Meta performs when the webhook URL is registered.</summary>
        [HttpGet]
        public IActionResult Verify(
            [FromQuery(Name = "hub.mode")] string? mode,
            [FromQuery(Name = "hub.verify_token")] string? verifyToken,
            [FromQuery(Name = "hub.challenge")] string? challenge)
        {
            string? expected = _settings.VerifyToken;
            bool ok = string.Equals(mode, "subscribe", StringComparison.Ordinal)
                      && !string.IsNullOrWhiteSpace(expected)
                      && string.Equals(verifyToken, expected, StringComparison.Ordinal);

            if (!ok)
            {
                _logger.LogWarning("Meta webhook verification rejected (mode={Mode}).", mode);
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            // Meta requires the raw challenge value echoed back as plain text.
            return Content(challenge ?? string.Empty, "text/plain");
        }

        /// <summary>Status callbacks (sent/delivered/read/failed) for previously sent messages.</summary>
        [HttpPost]
        public async Task<IActionResult> WhatsApp(CancellationToken cancellationToken)
        {
            // Meta expects a fast 200 regardless of processing outcome, or it retries
            // aggressively and can eventually disable the subscription — so failures
            // here are logged, never allowed to surface as a non-200 response.
            try
            {
                string body = await ReadBodyAsync(cancellationToken);

                // Authenticity: Meta signs the raw body with the app secret. Anything
                // unsigned or wrongly signed is refused, and so is every call while no
                // secret is configured (fail closed) — this endpoint is anonymous, so
                // without the check anyone who knew the URL could post fabricated
                // delivery statuses and change what the logs say happened.
                if (!HasValidSignature(body))
                {
                    return StatusCode(StatusCodes.Status403Forbidden);
                }

                IReadOnlyList<DeliveryReportUpdate> updates = MetaWebhookParser.ParseWhatsApp(body);
                int applied = await _whatsAppService.ApplyDeliveryReportsAsync(updates, cancellationToken);

                _logger.LogInformation("Meta WhatsApp webhook: parsed {Parsed}, applied {Applied}.", updates.Count, applied);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Meta WhatsApp webhook processing failed.");
            }

            return Ok();
        }

        /// <summary>
        /// Verifies <c>X-Hub-Signature-256: sha256=&lt;hex&gt;</c> against an
        /// HMAC-SHA256 of the raw request body keyed with the Meta app secret, using a
        /// constant-time comparison.
        /// </summary>
        private bool HasValidSignature(string body)
        {
            string? appSecret = _settings.AppSecret;
            if (string.IsNullOrWhiteSpace(appSecret))
            {
                _logger.LogWarning("Meta webhook call rejected: MetaWhatsApp:AppSecret is not configured.");
                return false;
            }

            string? header = Request.Headers["X-Hub-Signature-256"].FirstOrDefault();
            const string prefix = "sha256=";
            if (string.IsNullOrEmpty(header) || !header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Meta webhook call rejected: missing or malformed signature.");
                return false;
            }

            byte[] expected = System.Security.Cryptography.HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(appSecret), Encoding.UTF8.GetBytes(body));
            byte[] presented;
            try
            {
                presented = Convert.FromHexString(header[prefix.Length..]);
            }
            catch (FormatException)
            {
                _logger.LogWarning("Meta webhook call rejected: signature is not valid hex.");
                return false;
            }

            bool ok = System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(expected, presented);
            if (!ok)
            {
                _logger.LogWarning("Meta webhook call rejected: signature mismatch.");
            }

            return ok;
        }

        private async Task<string> ReadBodyAsync(CancellationToken cancellationToken)
        {
            Request.EnableBuffering();
            using var reader = new StreamReader(Request.Body, Encoding.UTF8, leaveOpen: true);
            string body = await reader.ReadToEndAsync(cancellationToken);
            Request.Body.Position = 0;
            return body;
        }
    }
}
