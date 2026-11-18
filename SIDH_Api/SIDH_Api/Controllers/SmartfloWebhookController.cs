using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SIDH_Api.Integrations.Smartflo;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Receives Smartflo's call webhooks (call hangup, and the disposition an agent sets on a dialer call) and records each
    /// call in the call log. Anonymous because Smartflo calls it server to server, and gated by a shared secret: set
    /// <c>Smartflo:WebhookSecret</c> and add the same value as a header named X-Webhook-Token under the webhook's Headers
    /// in the Smartflo portal. Fails closed: with no secret configured every call is refused.
    /// </summary>
    [ApiController]
    [Route("api/webhooks/smartflo")]
    [AllowAnonymous]
    public class SmartfloWebhookController : ControllerBase
    {
        private const string TokenHeader = "X-Webhook-Token";
        private const int MaxBodyBytes = 256 * 1024;

        private readonly ISmartfloCallEventService _events;
        private readonly SmartfloSettings _settings;
        private readonly ILogger<SmartfloWebhookController> _logger;

        public SmartfloWebhookController(ISmartfloCallEventService events, IOptions<SmartfloSettings> settings, ILogger<SmartfloWebhookController> logger)
        {
            _events = events;
            _settings = settings.Value;
            _logger = logger;
        }

        [HttpPost("call-events")]
        public async Task<IActionResult> CallEvent(CancellationToken cancellationToken)
        {
            if (!IsAuthorized())
            {
                return Unauthorized();
            }

            // Answer 200 once authorised: a failure on our side must not make Smartflo retry an event we already have.
            try
            {
                string body = await ReadBodyAsync(cancellationToken);
                SmartfloCallEvent? callEvent = SmartfloWebhookParser.Parse(body, Request.ContentType, _settings);
                if (callEvent is null)
                {
                    // The body is not logged: it carries the caller's number.
                    _logger.LogWarning("Smartflo call event could not be read ({Length} characters).", body.Length);
                    return Ok(new { received = 0, applied = 0 });
                }

                bool applied = await _events.ApplyAsync(callEvent, cancellationToken);
                return Ok(new { received = 1, applied = applied ? 1 : 0 });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Smartflo call event processing failed.");
                return Ok(new { received = 0, applied = 0 });
            }
        }

        private bool IsAuthorized()
        {
            string? secret = _settings.WebhookSecret;
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogWarning("Smartflo webhook call rejected: Smartflo:WebhookSecret is not configured.");
                return false;
            }

            string? presented = Request.Headers[TokenHeader].FirstOrDefault() ?? Request.Query["token"].FirstOrDefault();
            if (string.IsNullOrEmpty(presented))
            {
                _logger.LogWarning("Smartflo webhook call rejected: missing token.");
                return false;
            }

            bool ok = CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(secret));
            if (!ok)
            {
                _logger.LogWarning("Smartflo webhook call rejected: invalid token.");
            }

            return ok;
        }

        private async Task<string> ReadBodyAsync(CancellationToken cancellationToken)
        {
            Request.EnableBuffering();
            using var reader = new StreamReader(Request.Body, Encoding.UTF8, leaveOpen: true);
            char[] buffer = new char[MaxBodyBytes];
            int read = await reader.ReadBlockAsync(buffer, 0, buffer.Length);
            Request.Body.Position = 0;
            return new string(buffer, 0, read);
        }
    }
}
