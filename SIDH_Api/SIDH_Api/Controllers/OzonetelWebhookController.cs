using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Integrations.Ozonetel;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Receives Ozonetel's asynchronous bulk-upload result callback and completes
    /// the matching upload record. Unauthenticated (Ozonetel calls it
    /// server-to-server) but gated by a shared secret — configure
    /// <c>Ozonetel:CallbackSecret</c>; it is appended to the callBackUrl we send.
    /// </summary>
    [ApiController]
    [Route("api/webhooks/ozonetel")]
    [AllowAnonymous]
    public class OzonetelWebhookController : ControllerBase
    {
        private const string TokenHeader = "X-Webhook-Token";

        private readonly IOzonetelCampaignService _ozonetel;
        private readonly OzonetelSettings _settings;
        private readonly ILogger<OzonetelWebhookController> _logger;

        public OzonetelWebhookController(
            IOzonetelCampaignService ozonetel,
            IOptions<OzonetelSettings> settings,
            ILogger<OzonetelWebhookController> logger)
        {
            _ozonetel = ozonetel;
            _settings = settings.Value;
            _logger = logger;
        }

        [HttpPost("upload")]
        public async Task<IActionResult> UploadResult(CancellationToken cancellationToken)
        {
            if (!IsAuthorized())
            {
                return Unauthorized();
            }

            // Always answer 200 once authorized: a parse/apply failure on our side
            // must not make Ozonetel retry a result we already received.
            try
            {
                string body = await ReadBodyAsync(cancellationToken);
                OzonetelUploadCallback? callback = OzonetelWebhookParser.ParseUpload(body);

                if (callback is null)
                {
                    // The body is not logged: it can contain candidate phone numbers.
                    _logger.LogWarning("Ozonetel upload callback could not be parsed ({Length} characters).", body.Length);
                    return Ok(new { received = 0, applied = 0 });
                }

                int applied = await _ozonetel.ApplyUploadCallbackAsync(callback, cancellationToken);
                _logger.LogInformation(
                    "Ozonetel upload callback for {TransactionId}: applied {Applied}.",
                    callback.TransactionId, applied);

                return Ok(new { received = 1, applied });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ozonetel upload callback processing failed.");
                return Ok(new { received = 0, applied = 0 });
            }
        }

        /// <summary>
        /// True only when a secret is configured AND the request presents the
        /// matching token in the query string or the <c>X-Webhook-Token</c> header.
        ///
        /// Fails closed: with no secret configured every call is refused. The
        /// endpoint is anonymous, so a blank secret used to mean anyone who found the
        /// URL could post fabricated upload results. Leaving
        /// <c>Ozonetel:CallbackBaseUrl</c> empty (the default) means Ozonetel is never
        /// asked to call back, so nothing legitimate is lost.
        /// </summary>
        private bool IsAuthorized()
        {
            string? secret = _settings.CallbackSecret;
            if (string.IsNullOrWhiteSpace(secret))
            {
                _logger.LogWarning(
                    "Ozonetel webhook call rejected: Ozonetel:CallbackSecret is not configured.");
                return false;
            }

            string? presented = Request.Query["token"].FirstOrDefault()
                                 ?? Request.Headers[TokenHeader].FirstOrDefault();

            if (string.IsNullOrEmpty(presented))
            {
                _logger.LogWarning("Ozonetel webhook call rejected: missing token.");
                return false;
            }

            bool ok = CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(secret));

            if (!ok)
            {
                _logger.LogWarning("Ozonetel webhook call rejected: invalid token.");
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
