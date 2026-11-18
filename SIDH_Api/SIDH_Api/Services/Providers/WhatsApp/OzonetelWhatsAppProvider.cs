using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// WhatsApp gateway backed by Ozonetel's WhatsApp send API. Sends one approved
    /// template per call; the candidate's form-link code travels as the text of the
    /// template's dynamic URL button, and Ozonetel's template supplies the URL
    /// prefix (e.g. https://&lt;site&gt;/form/{{1}}). Selected when the active
    /// provider name (or WhatsApp:Provider) is "Ozonetel".
    ///
    /// Ozonetel has not documented the response body or a delivery callback, so a
    /// send is judged by the HTTP status (plus an explicit failure marker in the
    /// body, if any), the raw body is logged for later mapping, and status lookups
    /// stay "pending".
    /// </summary>
    public class OzonetelWhatsAppProvider : IWhatsAppProvider
    {
        public const string ProviderName = "Ozonetel";

        private readonly OzonetelWhatsAppSettings _settings;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<OzonetelWhatsAppProvider> _logger;

        public OzonetelWhatsAppProvider(
            IOptions<OzonetelWhatsAppSettings> settings,
            IHttpClientFactory httpClientFactory,
            ILogger<OzonetelWhatsAppProvider> logger)
        {
            _settings = settings.Value;
            _httpClientFactory = httpClientFactory;
            _logger = logger;
        }

        public string Name => ProviderName;

        public async Task<WhatsAppProviderResult> SendAsync(
            WhatsAppProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            if (!TryGetCredentials(configuration, out string apiKey, out string kookooId, out string? error))
            {
                return WhatsAppProviderResult.Rejected(error!);
            }

            if (_settings.UrlButtonIndex is not null && string.IsNullOrWhiteSpace(message.FormLinkCode))
            {
                return WhatsAppProviderResult.Rejected(
                    "No form-link code was supplied for the template's URL button.");
            }

            // The payload is sent exactly as built; the LOGGED copy is redacted. The
            // recipient's number is masked to its last four digits and every template
            // text value (body parameters and the per-candidate form-link code) is
            // replaced, so a log file never holds a candidate's contact detail or a
            // working link. The structure is unchanged, so the line is still enough
            // to show Ozonetel support the shape of the call (apikey masked as well).
            string json = JsonSerializer.Serialize(BuildPayload(message, kookooId), PayloadJson);
            string url = _settings.BaseUrl.TrimEnd('/') + "/" + _settings.SendPath.TrimStart('/');

            _logger.LogInformation(
                "Ozonetel WhatsApp request (ref {ReferenceId}):\ncurl --location '{Url}' \\\n  --header 'apikey: {ApiKey}' \\\n  --header 'Content-Type: application/json' \\\n  --data '{Json}'",
                message.ReferenceId, url, MaskKey(apiKey), RedactForLog(json));

            try
            {
                using HttpClient client = CreateClient(apiKey);
                using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                using HttpResponseMessage response =
                    await client.PostAsync(_settings.SendPath, content, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);

                // Logged verbatim, directly under the request line, so request and
                // response can be copied together and shared with Ozonetel support.
                _logger.LogInformation(
                    "Ozonetel WhatsApp response (ref {ReferenceId}): HTTP {Status} {Reason}\n{Headers}\n{Body}",
                    message.ReferenceId, (int)response.StatusCode, response.ReasonPhrase,
                    FormatHeaders(response), string.IsNullOrWhiteSpace(body) ? "(empty body)" : RedactForLog(body));

                if (!response.IsSuccessStatusCode || LooksLikeFailure(body))
                {
                    // Parameter values and the form-link code are deliberately not
                    // logged: they carry candidate details and a working link.
                    _logger.LogError(
                        "Ozonetel rejected WhatsApp send (template {Template}, ref {ReferenceId}, HTTP {Status}, {ParameterCount} parameter(s)): {Body}",
                        message.TemplateName, message.ReferenceId, (int)response.StatusCode,
                        message.Parameters.Count, RedactForLog(body));
                    return WhatsAppProviderResult.Rejected($"Ozonetel error: {ExtractMessage(body) ?? body}");
                }

                string messageId = ExtractMessageId(body) ?? $"ozonetel.{Guid.NewGuid():N}";

                // The response contract is undocumented, so the body is kept in the
                // log (redacted) for mapping later. Parameter values and the form-link
                // code are never logged.
                _logger.LogInformation(
                    "Ozonetel WhatsApp accepted (template {Template}, ref {ReferenceId}); message id {MessageId}; {ParameterCount} parameter(s).\n  Response: {Body}",
                    message.TemplateName, message.ReferenceId, messageId, message.Parameters.Count, RedactForLog(body));

                return WhatsAppProviderResult.Accepted(messageId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Ozonetel WhatsApp send failed for ref {ReferenceId}.", message.ReferenceId);
                return WhatsAppProviderResult.Rejected("Ozonetel WhatsApp send failed.");
            }
        }

        public Task<WhatsAppProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Ozonetel offers neither a status lookup nor (yet) a delivery callback,
            // so an accepted message stays "pending" beyond the initial "sent".
            return Task.FromResult(new WhatsAppProviderStatusResult { Status = WhatsAppStatus.Pending });
        }

        public Task<IReadOnlyList<WhatsAppTemplateInfo>> GetTemplatesAsync(
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // No listing API. The configured default template is reported as the one
            // available template so the execute dialog can preselect it; with nothing
            // configured the list is empty, which the service treats as "cannot
            // enumerate" and lets any template name through.
            if (string.IsNullOrWhiteSpace(_settings.DefaultTemplateName))
            {
                return Task.FromResult<IReadOnlyList<WhatsAppTemplateInfo>>(Array.Empty<WhatsAppTemplateInfo>());
            }

            IReadOnlyList<WhatsAppTemplateInfo> templates = new[]
            {
                new WhatsAppTemplateInfo
                {
                    Name = _settings.DefaultTemplateName.Trim(),
                    LanguageCode = string.IsNullOrWhiteSpace(_settings.DefaultLanguageCode) ? "en" : _settings.DefaultLanguageCode.Trim(),
                    Category = "UTILITY",
                    ParameterCount = 0,
                },
            };
            return Task.FromResult(templates);
        }

        public Task<WhatsAppTemplateCreateResult> CreateTemplateAsync(
            WhatsAppTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult(WhatsAppTemplateCreateResult.Rejected(
                "Ozonetel templates are created and approved in the Ozonetel portal, not through this API."));
        }

        // --------------------------------------------------------------- Payload

        /// <summary>Pretty-printed so the logged curl reads like Ozonetel's own sample.</summary>
        private static readonly JsonSerializerOptions PayloadJson = new()
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary>Response headers as "Name: value" lines (content-type, request ids, etc.).</summary>
        private static string FormatHeaders(HttpResponseMessage response)
        {
            IEnumerable<string> lines = response.Headers
                .Concat(response.Content.Headers)
                .Select(h => $"{h.Key}: {string.Join(", ", h.Value)}");
            return string.Join("\n", lines);
        }

        // A quoted "text" value in the template payload: body parameters and the
        // form-link code in the URL button both travel this way.
        private static readonly System.Text.RegularExpressions.Regex TextValue = new(
            "(\"text\"\\s*:\\s*)\"(?:[^\"\\\\]|\\\\.)*\"",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        // A run of 10-13 digits (a mobile number, with or without country code) that
        // is not part of a longer identifier or the 'kookoo_id' prefix after a colon.
        private static readonly System.Text.RegularExpressions.Regex DigitRun = new(
            @"(?<![\d:])\d{10,13}(?!\d)",
            System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>
        /// Makes a request or response body safe to write to a log: template text
        /// values are replaced and any mobile-number-shaped digit run is reduced to
        /// its last four digits.
        /// </summary>
        private static string RedactForLog(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return text ?? string.Empty;
            }

            string withoutText = TextValue.Replace(text, "$1\"[redacted]\"");
            return DigitRun.Replace(withoutText, m => PiiMasking.MaskPhone(m.Value) ?? "****");
        }

        /// <summary>First 4 and last 4 characters only, so a log line never leaks the key.</summary>
        private static string MaskKey(string key) =>
            key.Length <= 8 ? "****" : key[..4] + new string('*', key.Length - 8) + key[^4..];

        private object BuildPayload(WhatsAppProviderMessage message, string kookooId)
        {
            // Body placeholders {{1}}, {{2}}, … in the order supplied.
            var parameters = new Dictionary<string, object?>();
            for (int i = 0; i < message.Parameters.Count; i++)
            {
                parameters[(i + 1).ToString()] = new { type = "text", text = message.Parameters[i] ?? string.Empty };
            }

            var buttonParameters = new List<object>();
            if (_settings.UrlButtonIndex is int index)
            {
                buttonParameters.Add(new
                {
                    type = "button",
                    index = index.ToString(),
                    sub_type = "url",
                    parameters = new[] { new { type = "text", text = message.FormLinkCode! } },
                });
            }

            var payload = new Dictionary<string, object?>
            {
                ["recipient"] = new { id = ToInternationalNumber(message.MobileNumber) },
                ["kookoo_id"] = kookooId,
                ["type"] = "template",
                ["template"] = new
                {
                    name = message.TemplateName,
                    language = string.IsNullOrWhiteSpace(message.LanguageCode) ? "en" : message.LanguageCode.Trim(),
                    parameters,
                    buttonParameters,
                },
            };

            if (!string.IsNullOrWhiteSpace(_settings.HeaderImageUrl))
            {
                payload["header"] = new
                {
                    type = "image",
                    image = new { link = _settings.HeaderImageUrl },
                };
            }

            return payload;
        }

        // --------------------------------------------------------------- Helpers

        private bool TryGetCredentials(
            CommunicationProvider? configuration,
            out string apiKey,
            out string kookooId,
            out string? error)
        {
            apiKey = FirstNonEmpty(configuration?.ApiKey, _settings.ApiKey) ?? string.Empty;
            kookooId = FirstNonEmpty(configuration?.ApiSecret, _settings.KookooId) ?? string.Empty;

            if (string.IsNullOrWhiteSpace(apiKey))
            {
                error = "Ozonetel WhatsApp ApiKey is not configured.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(kookooId))
            {
                error = "Ozonetel WhatsApp KookooId (sender) is not configured.";
                return false;
            }

            error = null;
            return true;
        }

        private HttpClient CreateClient(string apiKey)
        {
            HttpClient client = _httpClientFactory.CreateClient();
            client.BaseAddress = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(_settings.TimeoutSeconds > 0 ? _settings.TimeoutSeconds : 30);
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Remove("apikey");
            client.DefaultRequestHeaders.Add("apikey", apiKey);
            return client;
        }

        /// <summary>
        /// Some gateways return HTTP 200 with an error inside the body. Until Ozonetel's
        /// contract is known, only an explicit failure marker counts as a failure.
        /// </summary>
        private static bool LooksLikeFailure(string body)
        {
            string? status = GetTopLevelString(body, "status", "success", "error");
            if (status is null)
            {
                return false;
            }

            string s = status.Trim().ToLowerInvariant();
            return s is "failure" or "failed" or "error" or "false";
        }

        private static string? ExtractMessage(string body) =>
            GetTopLevelString(body, "message", "error", "errorMessage", "description");

        private static string? ExtractMessageId(string body) =>
            GetTopLevelString(body, "messageId", "message_id", "msgId", "id", "transactionId", "requestId");

        private static string? GetTopLevelString(string body, params string[] names)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                string? direct = GetString(root, names);
                if (!string.IsNullOrWhiteSpace(direct))
                {
                    return direct;
                }

                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out JsonElement data))
                {
                    return GetString(data, names);
                }
            }
            catch (JsonException)
            {
                // Non-JSON body — nothing to extract.
            }

            return null;
        }

        private static string? GetString(JsonElement element, params string[] names)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (string name in names)
            {
                if (element.TryGetProperty(name, out JsonElement value)
                    && value.ValueKind is JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                {
                    return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
                }
            }

            return null;
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        /// <summary>Country code + national number, digits only, no "+" (e.g. 919992727486).</summary>
        private string ToInternationalNumber(string number)
        {
            string trimmed = (number ?? string.Empty).Trim();
            bool hadPlus = trimmed.StartsWith('+');
            string digits = new string(trimmed.Where(char.IsDigit).ToArray());

            if (hadPlus || string.IsNullOrWhiteSpace(_settings.DefaultCountryCode))
            {
                return digits;
            }

            string cc = new string(_settings.DefaultCountryCode.Where(char.IsDigit).ToArray());
            string national = digits.TrimStart('0');
            return national.StartsWith(cc, StringComparison.Ordinal) ? national : cc + national;
        }
    }
}
