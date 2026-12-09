using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// SMS through the Tata Tele Business Omni SMS API (POST /public/sms/messages, one recipient per call).
    ///
    /// Tata sends only DLT templates that were imported into its SMS Template Manager, addressed by template name, with
    /// the variable values in order ({{1}}, {{2}}, ...). So this provider never sends the rendered text: it sends the
    /// template name set on the campaign template's language variant and the values in the order the variables appear in
    /// that text. Final delivery arrives later on the Tata SMS webhook (<c>TataSmsWebhookController</c>), matched on the
    /// message id returned here. Tata has no API to look up a status or to register a template.
    /// </summary>
    public class TataSmsProvider : ISmsProvider
    {
        public const string ProviderName = "TataTele";

        public const int MaxValues = 20;
        public const int MaxValueLength = 200;

        /// <summary>
        /// Error codes that are about the account, the key or the template rather than this one message. The send stops
        /// on these (see <see cref="SmsProviderResult.StopSending"/>). Anything on 401, 403 or 404 also stops.
        /// </summary>
        private static readonly HashSet<string> StopCodes = new(StringComparer.OrdinalIgnoreCase)
        {
            "UNAUTHORIZED", "SMS_NOT_ENABLED", "CHANNEL_NOT_IN_PACKAGE",
            "BOT_ARCHIVED", "BOT_VALIDITY_EXPIRED", "ACCOUNT_TERMINATED", "BOT_DISABLED",
            "TEMPLATE_NOT_FOUND", "TEMPLATE_NOT_ACTIVE", "TEMPLATE_INCOMPLETE", "VARIABLES_MISMATCH",
            "MESSAGE_LIMIT_EXCEEDED", "CREDIT_LIMIT_EXCEEDED", "PRICING_NOT_FOUND",
        };

        private readonly TataSmsSettings _settings;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<TataSmsProvider> _logger;

        public TataSmsProvider(
            IOptions<TataSmsSettings> settings,
            IHttpClientFactory httpClientFactory,
            ILogger<TataSmsProvider> logger)
        {
            _settings = settings.Value;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public string Name => ProviderName;

        public async Task<SmsProviderResult> SendAsync(
            SmsProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // The key comes from configuration only (App Service setting, normally a Key Vault reference).
            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                return SmsProviderResult.Halted("The Tata Tele SMS API key is not set (App Service setting TataSms__ApiKey).");
            }

            if (message.TemplateValues is null)
            {
                return SmsProviderResult.Halted(
                    "Tata Tele sends only DLT-approved templates. Choose an SMS template for this campaign; free text cannot be sent.");
            }

            string? templateName = message.ProviderTemplateName?.Trim();
            if (string.IsNullOrEmpty(templateName))
            {
                return SmsProviderResult.Halted(
                    $"The campaign's SMS template has no Tata Tele template name for language '{message.Language ?? "en"}'. "
                    + "Enter it on the template's language in SMS Templates.");
            }

            if (message.TemplateValues.Count > MaxValues)
            {
                return SmsProviderResult.Halted(
                    $"The template has {message.TemplateValues.Count} variables; Tata Tele accepts at most {MaxValues}.");
            }

            if (message.TemplateValues.Any(v => (v ?? string.Empty).Length > MaxValueLength))
            {
                // Per candidate (a long name), so only this message fails. Never cut a value: a cut form link would not work.
                return SmsProviderResult.Rejected($"A template value is longer than {MaxValueLength} characters, which Tata Tele does not accept.");
            }

            string? to = ToInternational(message.MobileNumber, _settings.DefaultCountryCode);
            if (to is null)
            {
                return SmsProviderResult.Rejected("Invalid phone number.");
            }

            var template = new Dictionary<string, object?> { ["name"] = templateName };
            if (message.TemplateValues.Count > 0)
            {
                template["variables"] = message.TemplateValues.Select(v => v ?? string.Empty).ToArray();
            }

            var payload = new Dictionary<string, object?>
            {
                ["to"] = to,
                ["template"] = template,
            };

            string source = (_settings.Source ?? string.Empty).Trim();
            if (source.Length > 0)
            {
                payload["source"] = source.Length > 50 ? source[..50] : source;
            }

            try
            {
                using HttpClient client = CreateClient();
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    _settings.SendPath.TrimStart('/'), payload, cancellationToken);
                string body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    string? id = ReadString(body, "id");
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        _logger.LogError("Tata Tele accepted SMS for ref {ReferenceId} but returned no message id.", message.ReferenceId);
                        return SmsProviderResult.Rejected("Tata Tele returned no message id.");
                    }

                    // The values are not logged: they carry the candidate's name and form link.
                    _logger.LogInformation(
                        "Tata Tele SMS queued (ref {ReferenceId}, template {Template}); message id {MessageId}.",
                        message.ReferenceId, templateName, id);
                    return SmsProviderResult.Accepted(id);
                }

                (string? code, string? text, string? traceId) = ReadError(body);
                _logger.LogError(
                    "Tata Tele refused SMS for ref {ReferenceId} (HTTP {Status}, {Code}, trace {TraceId}): {Message}",
                    message.ReferenceId, (int)response.StatusCode, code, traceId, text);

                string error = Describe(response.StatusCode, code, text, templateName, message.TemplateValues.Count);
                return IsStop(response.StatusCode, code) ? SmsProviderResult.Halted(error) : SmsProviderResult.Rejected(error);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError("Tata Tele SMS send timed out for ref {ReferenceId}.", message.ReferenceId);
                return SmsProviderResult.Rejected("Tata Tele did not answer in time. The message can be retried.");
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Tata Tele SMS send failed for ref {ReferenceId}.", message.ReferenceId);
                return SmsProviderResult.Rejected("Could not reach Tata Tele. The message can be retried.");
            }
        }

        /// <summary>Tata reports delivery only through its webhook, so a message stays as it is until the callback arrives.</summary>
        public Task<SmsProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new SmsProviderStatusResult { Status = SmsStatus.Sent });

        public Task<SmsProviderTemplateResult> CreateTemplateAsync(
            SmsProviderTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(SmsProviderTemplateResult.Rejected(
                "Tata Tele has no API to register templates. Import the DLT-approved template in the Tata Omni SMS Template "
                + "Manager, then enter its name as the Tata Tele template name on the template's language."));

        // --------------------------------------------------------------- Helpers

        public static bool IsStop(HttpStatusCode status, string? code) =>
            status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                or HttpStatusCode.TooManyRequests
            || (code is not null && StopCodes.Contains(code));

        /// <summary>Plain-words error for the SMS log.</summary>
        public static string Describe(HttpStatusCode status, string? code, string? text, string templateName, int valueCount)
        {
            string detail = string.IsNullOrWhiteSpace(text) ? string.Empty : $" ({text})";
            string described = (code ?? string.Empty).ToUpperInvariant() switch
            {
                "INVALID_PHONE_NUMBER" => "Invalid phone number.",
                "UNAUTHORIZED" => $"Tata Tele did not accept the API key{detail}.",
                "SMS_NOT_ENABLED" => "The SMS channel is not enabled on the Tata Tele account.",
                "CHANNEL_NOT_IN_PACKAGE" => "SMS is not included in the Tata Tele package.",
                "BOT_ARCHIVED" or "BOT_VALIDITY_EXPIRED" or "ACCOUNT_TERMINATED" or "BOT_DISABLED"
                    => $"The Tata Tele account cannot send{detail}.",
                "TEMPLATE_NOT_FOUND" => $"Tata Tele has no SMS template named '{templateName}'.",
                "TEMPLATE_NOT_ACTIVE" => $"The Tata Tele SMS template '{templateName}' is not active.",
                "TEMPLATE_INCOMPLETE" => $"The Tata Tele SMS template '{templateName}' has no sender header or no DLT template id.",
                "VARIABLES_MISMATCH" => $"{valueCount} value(s) were sent but the Tata Tele template '{templateName}' expects a different number. "
                                        + "Check that the template text here matches the DLT-approved text.",
                "MESSAGE_LIMIT_EXCEEDED" => "The Tata Tele message limit is used up.",
                "CREDIT_LIMIT_EXCEEDED" => "The Tata Tele credit limit is used up.",
                "PRICING_NOT_FOUND" => "Tata Tele has no SMS pricing set for this account.",
                "BAD_REQUEST" => $"Tata Tele did not accept the request{detail}.",
                _ => (int)status >= 500
                    ? $"Tata Tele could not send the SMS{detail}. It can be retried."
                    : status == HttpStatusCode.TooManyRequests
                        ? "Tata Tele is limiting the number of requests. Try again later."
                        : $"Tata Tele error {(int)status}{(string.IsNullOrWhiteSpace(code) ? string.Empty : " " + code)}{detail}.",
            };

            return described.Length > 1000 ? described[..1000] : described;
        }

        /// <summary>
        /// Tata wants the number with its country code, for example +919876543210. A number that already starts with + is
        /// kept as given; otherwise leading zeros are dropped and the default country code is added unless already present
        /// on a number longer than ten digits. Null when nothing usable is left.
        /// </summary>
        public static string? ToInternational(string? number, string? defaultCountryCode)
        {
            string trimmed = (number ?? string.Empty).Trim();
            string digits = new string(trimmed.Where(char.IsDigit).ToArray());
            if (digits.Length < 8)
            {
                return null;
            }

            if (trimmed.StartsWith('+'))
            {
                return "+" + digits;
            }

            string national = digits.TrimStart('0');
            string cc = new string((defaultCountryCode ?? string.Empty).Where(char.IsDigit).ToArray());
            if (cc.Length == 0)
            {
                return "+" + national;
            }

            return national.Length > 10 && national.StartsWith(cc, StringComparison.Ordinal)
                ? "+" + national
                : "+" + cc + national;
        }

        private static string? ReadString(string body, string name)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                return doc.RootElement.ValueKind == JsonValueKind.Object
                       && doc.RootElement.TryGetProperty(name, out JsonElement value)
                       && value.ValueKind == JsonValueKind.String
                    ? value.GetString()
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Reads {"status":"error","error":{"code":"...","message":"..." or [...]},"traceId":"..."}.</summary>
        public static (string? Code, string? Message, string? TraceId) ReadError(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return (null, null, null);
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return (null, null, null);
                }

                string? traceId = root.TryGetProperty("traceId", out JsonElement t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (!root.TryGetProperty("error", out JsonElement error) || error.ValueKind != JsonValueKind.Object)
                {
                    return (null, null, traceId);
                }

                string? code = error.TryGetProperty("code", out JsonElement c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                string? text = null;
                if (error.TryGetProperty("message", out JsonElement m))
                {
                    text = m.ValueKind switch
                    {
                        JsonValueKind.String => m.GetString(),
                        JsonValueKind.Array => string.Join("; ", m.EnumerateArray()
                            .Where(x => x.ValueKind == JsonValueKind.String)
                            .Select(x => x.GetString())),
                        _ => null,
                    };
                }

                return (code, text, traceId);
            }
            catch (JsonException)
            {
                return (null, null, null);
            }
        }

        private HttpClient CreateClient()
        {
            HttpClient client = _httpClientFactory.CreateClient(ProviderName);
            client.BaseAddress = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Max(5, _settings.TimeoutSeconds));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ApiKey!.Trim());
            return client;
        }
    }
}
