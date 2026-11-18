using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Msg91;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Receives MSG91 delivery-report (DLR) callbacks and reconciles the stored
    /// SMS / WhatsApp logs. These endpoints are unauthenticated (MSG91 calls them
    /// server-to-server) but gated by an optional shared secret — configure
    /// <c>Msg91:WebhookSecret</c> and register the same value as the <c>token</c>
    /// query parameter (or <c>X-Webhook-Token</c> header) on the MSG91 callback URL.
    /// </summary>
    [ApiController]
    [Route("api/webhooks/msg91")]
    [AllowAnonymous]
    public class Msg91WebhookController : ControllerBase
    {
        private const string TokenHeader = "X-Webhook-Token";

        private readonly ISmsService _smsService;
        private readonly IWhatsAppService _whatsAppService;
        private readonly Msg91Settings _settings;
        private readonly ILogger<Msg91WebhookController> _logger;

        public Msg91WebhookController(
            ISmsService smsService,
            IWhatsAppService whatsAppService,
            IOptions<Msg91Settings> settings,
            ILogger<Msg91WebhookController> logger)
        {
            _smsService = smsService;
            _whatsAppService = whatsAppService;
            _settings = settings.Value;
            _logger = logger;
        }

        [HttpPost("sms")]
        public async Task<IActionResult> Sms(CancellationToken cancellationToken)
        {
            if (!IsAuthorized())
            {
                return Unauthorized();
            }

            string body = await ReadBodyAsync(cancellationToken);
            IReadOnlyList<DeliveryReportUpdate> updates = Msg91WebhookParser.ParseSms(body);
            int applied = await _smsService.ApplyDeliveryReportsAsync(updates, cancellationToken);

            _logger.LogInformation("MSG91 SMS DLR: parsed {Parsed}, applied {Applied}.", updates.Count, applied);
            return Ok(new { received = updates.Count, applied });
        }

        [HttpPost("whatsapp")]
        public async Task<IActionResult> WhatsApp(CancellationToken cancellationToken)
        {
            if (!IsAuthorized())
            {
                return Unauthorized();
            }

            string body = await ReadBodyAsync(cancellationToken);
            IReadOnlyList<DeliveryReportUpdate> updates = Msg91WebhookParser.ParseWhatsApp(body);
            int applied = await _whatsAppService.ApplyDeliveryReportsAsync(updates, cancellationToken);

            _logger.LogInformation("MSG91 WhatsApp DLR: parsed {Parsed}, applied {Applied}.", updates.Count, applied);
            return Ok(new { received = updates.Count, applied });
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>
        /// True when no secret is configured (dev), or the request presents the
        /// matching token in the query string or the <c>X-Webhook-Token</c> header.
        /// </summary>
        private bool IsAuthorized()
        {
            string? secret = _settings.WebhookSecret;
            if (string.IsNullOrWhiteSpace(secret))
            {
                return true;
            }

            string? presented = Request.Query["token"].FirstOrDefault()
                                 ?? Request.Headers[TokenHeader].FirstOrDefault();

            if (string.IsNullOrEmpty(presented))
            {
                _logger.LogWarning("MSG91 webhook call rejected: missing token.");
                return false;
            }

            bool ok = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(secret));

            if (!ok)
            {
                _logger.LogWarning("MSG91 webhook call rejected: invalid token.");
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
