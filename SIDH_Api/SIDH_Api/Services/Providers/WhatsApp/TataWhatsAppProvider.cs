using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Sms;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// WhatsApp through the Tata Tele Business Omni WhatsApp API (POST /whatsapp-cloud/messages, one approved template
    /// per call). The body values come from the caller or, when it sends none, from TataWhatsApp:BodyParameters filled
    /// with the candidate's variables; the candidate's form-link code goes in the template's dynamic URL button.
    ///
    /// Status arrives later on the Tata WhatsApp webhook (<c>TataWhatsAppWebhookController</c>). Tata's callbacks do not
    /// carry the id this call returns, so every message also carries our own tracking value (custom_callback_data, see
    /// <see cref="WhatsAppCallbackData"/>), which Tata returns on each callback. Tata has no status lookup and no
    /// template list; it can say whether one template is approved in one language, which runs use before sending.
    /// </summary>
    public class TataWhatsAppProvider : IWhatsAppProvider
    {
        public const string ProviderName = "TataTele";

        public const int MaxValueLength = 1000;

        /// <summary>Words in an error code that mean the account, the token or the template is the problem, not this message.</summary>
        private static readonly string[] StopCodeWords =
        {
            "AUTH", "TOKEN", "TEMPLATE", "CREDIT", "BALANCE", "LIMIT", "ACCOUNT", "WABA",
            "DISABLED", "EXPIRED", "NOT_ENABLED", "PACKAGE", "PRICING",
        };

        private readonly TataWhatsAppSettings _settings;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ITemplateRenderer _renderer;
        private readonly ILogger<TataWhatsAppProvider> _logger;

        public TataWhatsAppProvider(
            IOptions<TataWhatsAppSettings> settings,
            IHttpClientFactory httpClientFactory,
            ITemplateRenderer renderer,
            ILogger<TataWhatsAppProvider> logger)
        {
            _settings = settings.Value;
            _httpClientFactory = httpClientFactory;
            _renderer = renderer;
            _logger = logger;
        }

        public string Name => ProviderName;

        public async Task<WhatsAppProviderResult> SendAsync(
            WhatsAppProviderMessage message,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // The token comes from configuration only (App Service setting, normally a Key Vault reference).
            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                return WhatsAppProviderResult.Halted(
                    "The Tata Tele WhatsApp access token is not set (App Service setting TataWhatsApp__ApiKey).");
            }

            string templateName = (message.TemplateName ?? string.Empty).Trim();
            if (templateName.Length == 0)
            {
                return WhatsAppProviderResult.Halted(
                    "No WhatsApp template is set. Set TataWhatsApp__DefaultTemplateName to the approved Tata template name.");
            }

            IReadOnlyList<string>? values = BodyValues(message);
            if (values is null)
            {
                return WhatsAppProviderResult.Rejected("The candidate's details were not available to fill the template.");
            }

            if (values.Any(v => v.Length > MaxValueLength))
            {
                return WhatsAppProviderResult.Rejected($"A template value is longer than {MaxValueLength} characters.");
            }

            if (_settings.UrlButtonIndex is not null && string.IsNullOrWhiteSpace(message.FormLinkCode))
            {
                return WhatsAppProviderResult.Rejected("No form link was available for the template's link button.");
            }

            string? to = TataSmsProvider.ToInternational(message.MobileNumber, _settings.DefaultCountryCode);
            if (to is null)
            {
                return WhatsAppProviderResult.Rejected("Invalid phone number.");
            }

            string language = ToTataLanguage(message.LanguageCode);
            Dictionary<string, object?> payload = BuildPayload(
                to, templateName, language, values, _settings.UrlButtonIndex, message.FormLinkCode, _settings.Source,
                message.CallbackData);

            try
            {
                using HttpClient client = CreateClient();
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    _settings.SendPath.TrimStart('/'), payload, cancellationToken);
                string body = await response.Content.ReadAsStringAsync(cancellationToken);

                (string? code, string? text) = ReadError(body);
                if (response.IsSuccessStatusCode && code is null)
                {
                    string? id = ReadId(body);
                    if (string.IsNullOrWhiteSpace(id))
                    {
                        // Callbacks are matched on our own tracking value, so a missing id does not lose the status.
                        id = $"tata-wa-{Guid.NewGuid():N}";
                        _logger.LogWarning("Tata Tele accepted WhatsApp for ref {ReferenceId} but returned no id.", message.ReferenceId);
                    }

                    // Values, number and link are not logged: they are the candidate's details.
                    _logger.LogInformation(
                        "Tata Tele WhatsApp accepted (ref {ReferenceId}, template {Template}, language {Language}); id {MessageId}.",
                        message.ReferenceId, templateName, language, id);
                    return WhatsAppProviderResult.Accepted(id);
                }

                _logger.LogError(
                    "Tata Tele refused WhatsApp for ref {ReferenceId} (HTTP {Status}, {Code}, template {Template}, language {Language}): {Message}",
                    message.ReferenceId, (int)response.StatusCode, code, templateName, language, text);

                string error = Describe(response.StatusCode, code, text, templateName, language);
                return IsStop(response.StatusCode, code)
                    ? WhatsAppProviderResult.Halted(error)
                    : WhatsAppProviderResult.Rejected(error);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                _logger.LogError("Tata Tele WhatsApp send timed out for ref {ReferenceId}.", message.ReferenceId);
                return WhatsAppProviderResult.Rejected("Tata Tele did not answer in time. The message can be retried.");
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Tata Tele WhatsApp send failed for ref {ReferenceId}.", message.ReferenceId);
                return WhatsAppProviderResult.Rejected("Could not reach Tata Tele. The message can be retried.");
            }
        }

        /// <summary>Tata reports status only through its webhook, so a message stays as it is until a callback arrives.</summary>
        public Task<WhatsAppProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new WhatsAppProviderStatusResult { Status = WhatsAppStatus.Sent });

        /// <summary>
        /// Tata has no template list, so the configured template is reported as the one available. The campaign run then
        /// uses it without asking the operator; with nothing configured the list is empty and the run asks for a template.
        /// </summary>
        public Task<IReadOnlyList<WhatsAppTemplateInfo>> GetTemplatesAsync(
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_settings.DefaultTemplateName))
            {
                return Task.FromResult<IReadOnlyList<WhatsAppTemplateInfo>>(Array.Empty<WhatsAppTemplateInfo>());
            }

            IReadOnlyList<WhatsAppTemplateInfo> templates = new[]
            {
                new WhatsAppTemplateInfo
                {
                    Name = _settings.DefaultTemplateName.Trim(),
                    LanguageCode = "en",
                    Category = "UTILITY",
                    ParameterCount = _settings.BodyParameters.Length,
                },
            };
            return Task.FromResult(templates);
        }

        public async Task<WhatsAppTemplateCheck> CheckTemplateAsync(
            string templateName,
            string languageCode,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            if (!_settings.CheckTemplateBeforeRun)
            {
                return WhatsAppTemplateCheck.NotChecked;
            }

            if (string.IsNullOrWhiteSpace(_settings.ApiKey))
            {
                return new WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome.Halt,
                    "The Tata Tele WhatsApp access token is not set (App Service setting TataWhatsApp__ApiKey).");
            }

            string language = ToTataLanguage(languageCode);
            string path = _settings.TemplateStatusPath.TrimStart('/')
                          + "?name=" + Uri.EscapeDataString(templateName.Trim())
                          + "&language=" + Uri.EscapeDataString(language);

            try
            {
                using HttpClient client = CreateClient();
                using HttpResponseMessage response = await client.GetAsync(path, cancellationToken);
                string body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (response.IsSuccessStatusCode)
                {
                    (bool found, string? status) = ReadTemplateStatus(body);
                    _logger.LogInformation("Tata Tele template {Template} ({Language}): found {Found}, status {Status}.",
                        templateName, language, found, status);
                    return found && string.Equals(status, "APPROVED", StringComparison.OrdinalIgnoreCase)
                        ? new WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome.Approved, status)
                        : new WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome.NotApproved,
                            found ? $"status {status ?? "unknown"}" : "not found");
                }

                (string? code, string? text) = ReadError(body);
                _logger.LogWarning("Tata Tele template check for {Template} ({Language}) failed (HTTP {Status}, {Code}): {Message}",
                    templateName, language, (int)response.StatusCode, code, text);

                // A bad request is about this name or language; anything else (token, account, Tata down) stops the run.
                return response.StatusCode == HttpStatusCode.BadRequest
                    ? new WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome.NotApproved, text ?? code ?? "not found")
                    : new WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome.Halt,
                        "Could not confirm the WhatsApp template with Tata Tele: "
                        + Describe(response.StatusCode, code, text, templateName, language));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome.Halt,
                    "Tata Tele did not answer in time when checking the WhatsApp template. Try again later.");
            }
            catch (HttpRequestException ex)
            {
                _logger.LogError(ex, "Tata Tele template check failed for {Template} ({Language}).", templateName, language);
                return new WhatsAppTemplateCheck(WhatsAppTemplateCheckOutcome.Halt,
                    "Could not reach Tata Tele to check the WhatsApp template. Try again later.");
            }
        }

        public Task<WhatsAppTemplateCreateResult> CreateTemplateAsync(
            WhatsAppTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(WhatsAppTemplateCreateResult.Rejected(
                "Tata Tele WhatsApp templates are created and approved in the Tata Omni Template Manager, not here."));

        // --------------------------------------------------------------- Helpers

        /// <summary>The body values: the caller's, or the configured ones filled with the candidate's variables. Null when they cannot be filled.</summary>
        private IReadOnlyList<string>? BodyValues(WhatsAppProviderMessage message)
        {
            if (message.Parameters.Count > 0)
            {
                return message.Parameters.Select(CleanValue).ToList();
            }

            if (_settings.BodyParameters.Length == 0)
            {
                return Array.Empty<string>();
            }

            if (message.Variables is null)
            {
                return null;
            }

            return _settings.BodyParameters
                .Select(p => CleanValue(_renderer.Render(p ?? string.Empty, message.Variables)))
                .ToList();
        }

        /// <summary>
        /// WhatsApp refuses a value with a new line, a tab or more than four spaces in a row, and an empty value. So line
        /// breaks and runs of spaces become one space, and an empty value becomes "-".
        /// </summary>
        public static string CleanValue(string? value)
        {
            var sb = new StringBuilder((value ?? string.Empty).Length);
            bool lastSpace = false;
            foreach (char c in value ?? string.Empty)
            {
                bool space = char.IsWhiteSpace(c);
                if (space && lastSpace)
                {
                    continue;
                }

                sb.Append(space ? ' ' : c);
                lastSpace = space;
            }

            string cleaned = sb.ToString().Trim();
            return cleaned.Length == 0 ? "-" : cleaned;
        }

        private string ToTataLanguage(string? languageCode)
        {
            string code = string.IsNullOrWhiteSpace(languageCode) ? "en" : languageCode.Trim();
            return _settings.LanguageCodes.TryGetValue(code, out string? mapped) && !string.IsNullOrWhiteSpace(mapped)
                ? mapped.Trim()
                : code;
        }

        public static Dictionary<string, object?> BuildPayload(
            string to, string templateName, string language, IReadOnlyList<string> values,
            int? urlButtonIndex, string? formLinkCode, string? source, string? callbackData)
        {
            var components = new List<object>();
            if (values.Count > 0)
            {
                components.Add(new Dictionary<string, object?>
                {
                    ["type"] = "body",
                    ["parameters"] = values.Select(v => new Dictionary<string, object?> { ["type"] = "text", ["text"] = v }).ToArray(),
                });
            }

            if (urlButtonIndex is int index && !string.IsNullOrWhiteSpace(formLinkCode))
            {
                components.Add(new Dictionary<string, object?>
                {
                    ["type"] = "button",
                    ["sub_type"] = "URL",
                    ["index"] = index,
                    ["parameters"] = new[] { new Dictionary<string, object?> { ["type"] = "text", ["text"] = formLinkCode } },
                });
            }

            var payload = new Dictionary<string, object?>
            {
                ["to"] = to,
                ["type"] = "template",
                ["template"] = new Dictionary<string, object?>
                {
                    ["name"] = templateName,
                    ["language"] = new Dictionary<string, object?> { ["code"] = language },
                    ["components"] = components,
                },
            };

            string label = (source ?? string.Empty).Trim();
            if (label.Length > 0)
            {
                payload["source"] = label;
            }

            if (!string.IsNullOrWhiteSpace(callbackData))
            {
                payload["metaData"] = new Dictionary<string, object?> { ["custom_callback_data"] = callbackData };
            }

            return payload;
        }

        public static bool IsStop(HttpStatusCode status, string? code)
        {
            if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                or HttpStatusCode.TooManyRequests)
            {
                return true;
            }

            string upper = (code ?? string.Empty).ToUpperInvariant();
            return upper.Length > 0 && StopCodeWords.Any(w => upper.Contains(w, StringComparison.Ordinal));
        }

        /// <summary>Plain-words error for the WhatsApp log.</summary>
        public static string Describe(HttpStatusCode status, string? code, string? text, string templateName, string language)
        {
            string detail = string.IsNullOrWhiteSpace(text) ? string.Empty : $" ({text})";
            string upper = (code ?? string.Empty).ToUpperInvariant();
            string described =
                status == HttpStatusCode.Unauthorized || upper.Contains("AUTH", StringComparison.Ordinal)
                    ? $"Tata Tele did not accept the WhatsApp access token{detail}."
                : status == HttpStatusCode.TooManyRequests
                    ? "Tata Tele is limiting the number of requests. Try again later."
                : upper.Contains("TEMPLATE", StringComparison.Ordinal)
                    ? $"Tata Tele could not use the WhatsApp template '{templateName}' in language '{language}'{detail}."
                : upper.Contains("CREDIT", StringComparison.Ordinal) || upper.Contains("BALANCE", StringComparison.Ordinal)
                    ? $"The Tata Tele WhatsApp credit is used up{detail}."
                : (int)status >= 500
                    ? $"Tata Tele could not send the WhatsApp message{detail}. It can be retried."
                : $"Tata Tele error {(int)status}{(string.IsNullOrWhiteSpace(code) ? string.Empty : " " + code)}{detail}.";

            return described.Length > 1000 ? described[..1000] : described;
        }

        /// <summary>
        /// Reads Tata's WhatsApp error body {"status":"ERROR","status_code":401,"error":"UNAUTHORIZED","error_code":"AUTH_FAILED",
        /// "description":"..."} and the Omni form {"status":"error","error":{"code":"...","message":"..."}}. (null, null) when
        /// the body is not an error.
        /// </summary>
        public static (string? Code, string? Message) ReadError(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return (null, null);
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return (null, null);
                }

                string? status = Str(root, "status");
                bool isError = string.Equals(status, "error", StringComparison.OrdinalIgnoreCase)
                               || root.TryGetProperty("error", out _)
                               || root.TryGetProperty("error_code", out _);
                if (!isError)
                {
                    return (null, null);
                }

                if (root.TryGetProperty("error", out JsonElement nested) && nested.ValueKind == JsonValueKind.Object)
                {
                    string? nestedText = nested.TryGetProperty("message", out JsonElement m)
                        ? m.ValueKind switch
                        {
                            JsonValueKind.String => m.GetString(),
                            JsonValueKind.Array => string.Join("; ", m.EnumerateArray()
                                .Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString())),
                            _ => null,
                        }
                        : null;
                    return (Str(nested, "code") ?? "ERROR", nestedText);
                }

                string code = Str(root, "error_code") ?? Str(root, "error") ?? "ERROR";
                string? message = Str(root, "description") ?? Str(root, "message")
                                  ?? (Str(root, "error_code") is not null ? Str(root, "error") : null);
                return (code, message);
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }

        private static string? ReadId(string body)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                // The published schema spells the property "id:"; the examples use "id".
                return Str(doc.RootElement, "id") ?? Str(doc.RootElement, "id:");
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>Reads {"templateFound":true,"data":{"status":"APPROVED",...}}.</summary>
        public static (bool Found, string? Status) ReadTemplateStatus(string body)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    return (false, null);
                }

                bool found = root.TryGetProperty("templateFound", out JsonElement f) && f.ValueKind == JsonValueKind.True;
                string? status = root.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
                    ? Str(data, "status")
                    : null;
                return (found, status);
            }
            catch (JsonException)
            {
                return (false, null);
            }
        }

        private static string? Str(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private HttpClient CreateClient()
        {
            HttpClient client = _httpClientFactory.CreateClient(ProviderName);
            client.BaseAddress = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Max(5, _settings.TimeoutSeconds));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            // The docs show the access token as the whole Authorization value; a value that already has a scheme is kept.
            string token = _settings.ApiKey!.Trim();
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", token);
            return client;
        }
    }
}
