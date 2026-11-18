using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Msg91;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Real WhatsApp Business gateway backed by MSG91. Credentials come from the
    /// active CommunicationProvider row (ApiKey = AuthKey, BaseUrl = integrated
    /// number) when present, otherwise from the "Msg91" config section. Selected
    /// when the active WhatsApp provider name is "MSG91". Supports sending approved
    /// templates, listing templates, and submitting new templates for approval.
    /// </summary>
    public class Msg91WhatsAppProvider : IWhatsAppProvider
    {
        public const string ProviderName = "MSG91";

        private readonly Msg91Settings _settings;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<Msg91WhatsAppProvider> _logger;

        public Msg91WhatsAppProvider(
            IOptions<Msg91Settings> settings,
            IHttpClientFactory httpClientFactory,
            ILogger<Msg91WhatsAppProvider> logger)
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
            if (!TryGetCredentials(configuration, out string authKey, out string integratedNumber, out string? error))
            {
                return WhatsAppProviderResult.Rejected(error!);
            }

            string to = ToMsg91Number(message.MobileNumber);

            // Map positional parameters to MSG91's body_1, body_2, … component values.
            var components = new Dictionary<string, object?>();
            for (int i = 0; i < message.Parameters.Count; i++)
            {
                components[$"body_{i + 1}"] = new { type = "text", value = message.Parameters[i] };
            }

            var template = new Dictionary<string, object?>
            {
                ["name"] = message.TemplateName,
                ["language"] = new { code = message.LanguageCode, policy = "deterministic" },
                ["to_and_components"] = new[]
                {
                    new { to = new[] { to }, components },
                },
            };

            // Some WABAs require the template namespace on the send payload.
            if (!string.IsNullOrWhiteSpace(_settings.WhatsApp.Namespace))
            {
                template["namespace"] = _settings.WhatsApp.Namespace;
            }

            var payload = new
            {
                integrated_number = integratedNumber,
                content_type = "template",
                payload = new
                {
                    messaging_product = "whatsapp",
                    type = "template",
                    template,
                },
            };

            try
            {
                using HttpClient client = CreateClient(authKey);
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    _settings.WhatsApp.SendPath, payload, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError(
                        "MSG91 rejected WhatsApp send (template {Template}, ref {ReferenceId}, HTTP {Status}): {Body}\n  Parameters: {Parameters}",
                        message.TemplateName, message.ReferenceId, (int)response.StatusCode, body, message.Parameters);
                    return WhatsAppProviderResult.Rejected($"MSG91 error: {ExtractMessage(body) ?? body}");
                }

                string messageId = ExtractRequestId(body) ?? $"msg91.{Guid.NewGuid():N}";
                // Parameters are logged (transient Serilog output only, never the
                // WhatsAppLog table) so an auditor can verify exactly what was sent —
                // the rendered values carry candidate PII, which the DB never persists.
                _logger.LogInformation(
                    "MSG91 WhatsApp accepted (template {Template}, ref {ReferenceId}); request id {MessageId}.\n  Parameters: {Parameters}",
                    message.TemplateName, message.ReferenceId, messageId, message.Parameters);

                return WhatsAppProviderResult.Accepted(messageId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "MSG91 WhatsApp send failed for ref {ReferenceId}.", message.ReferenceId);
                return WhatsAppProviderResult.Rejected("MSG91 WhatsApp send failed.");
            }
        }

        public Task<WhatsAppProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // MSG91 delivers WhatsApp status transitions (sent/delivered/read/failed)
            // through its webhook callback, not a synchronous fetch-by-id call, so an
            // in-flight message stays "pending" here until the webhook reconciles it.
            return Task.FromResult(new WhatsAppProviderStatusResult { Status = WhatsAppStatus.Pending });
        }

        public async Task<IReadOnlyList<WhatsAppTemplateInfo>> GetTemplatesAsync(
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            if (!TryGetCredentials(configuration, out string authKey, out string integratedNumber, out _))
            {
                return Array.Empty<WhatsAppTemplateInfo>();
            }

            try
            {
                using HttpClient client = CreateClient(authKey);
                string path = _settings.WhatsApp.TemplatesPath.TrimEnd('/') + "/" + integratedNumber;
                using HttpResponseMessage response = await client.GetAsync(path, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogWarning("MSG91 get-templates failed (HTTP {Status}): {Body}", (int)response.StatusCode, body);
                    return Array.Empty<WhatsAppTemplateInfo>();
                }

                return ParseTemplates(body);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "MSG91 get-templates request failed.");
                return Array.Empty<WhatsAppTemplateInfo>();
            }
        }

        public async Task<WhatsAppTemplateCreateResult> CreateTemplateAsync(
            WhatsAppTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            if (!TryGetCredentials(configuration, out string authKey, out string integratedNumber, out string? error))
            {
                return WhatsAppTemplateCreateResult.Rejected(error!);
            }

            // Build the WhatsApp template component list (header / body / footer).
            var components = new List<object>();
            Dictionary<string, object?>? header = BuildHeaderComponent(draft);
            if (header is not null)
            {
                components.Add(header);
            }

            var bodyComponent = new Dictionary<string, object?>
            {
                ["type"] = "BODY",
                ["text"] = draft.Body,
            };
            if (draft.Example.Count > 0)
            {
                bodyComponent["example"] = new { body_text = new[] { draft.Example.ToArray() } };
            }

            components.Add(bodyComponent);
            if (!string.IsNullOrWhiteSpace(draft.Footer))
            {
                components.Add(new { type = "FOOTER", text = draft.Footer });
            }

            if (draft.Buttons.Count > 0)
            {
                components.Add(new
                {
                    type = "BUTTONS",
                    buttons = draft.Buttons.Select(ToMsg91Button).ToArray(),
                });
            }

            var payload = new
            {
                integrated_number = integratedNumber,
                template_name = draft.Name,
                language = draft.LanguageCode,
                category = draft.Category,
                components,
            };

            try
            {
                using HttpClient client = CreateClient(authKey);
                string path = _settings.WhatsApp.CreateTemplatePath.TrimEnd('/') + "/" + integratedNumber;
                using HttpResponseMessage response = await client.PostAsJsonAsync(path, payload, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError(
                        "MSG91 create-template failed for {Template} (HTTP {Status}): {Body}",
                        draft.Name, (int)response.StatusCode, body);
                    return WhatsAppTemplateCreateResult.Rejected($"MSG91 error: {ExtractMessage(body) ?? body}");
                }

                (string? templateId, string? status) = ParseCreateTemplateResponse(body);
                _logger.LogInformation(
                    "MSG91 template {Template} submitted; id {TemplateId}, status {Status}.",
                    draft.Name, templateId, status);

                return WhatsAppTemplateCreateResult.Accepted(draft.Name, templateId, status);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "MSG91 create-template request failed for {Template}.", draft.Name);
                return WhatsAppTemplateCreateResult.Rejected("MSG91 template creation failed.");
            }
        }

        // --------------------------------------------------------------- Helpers

        private bool TryGetCredentials(
            CommunicationProvider? configuration,
            out string authKey,
            out string integratedNumber,
            out string? error)
        {
            authKey = FirstNonEmpty(configuration?.ApiKey, _settings.AuthKey) ?? string.Empty;
            integratedNumber = FirstNonEmpty(configuration?.BaseUrl, _settings.WhatsApp.IntegratedNumber) ?? string.Empty;

            if (string.IsNullOrWhiteSpace(authKey))
            {
                error = "MSG91 AuthKey is not configured.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(integratedNumber))
            {
                error = "A MSG91 WhatsApp integrated number is not configured.";
                return false;
            }

            error = null;
            return true;
        }

        private HttpClient CreateClient(string authKey)
        {
            // WhatsApp is documented on api.msg91.com; fall back to the shared base URL.
            string baseUrl = string.IsNullOrWhiteSpace(_settings.WhatsApp.BaseUrl)
                ? _settings.BaseUrl
                : _settings.WhatsApp.BaseUrl;

            HttpClient client = _httpClientFactory.CreateClient();
            client.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Remove("authkey");
            client.DefaultRequestHeaders.Add("authkey", authKey);
            return client;
        }

        private static IReadOnlyList<WhatsAppTemplateInfo> ParseTemplates(string body)
        {
            var list = new List<WhatsAppTemplateInfo>();
            if (string.IsNullOrWhiteSpace(body))
            {
                return list;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);

                // MSG91 wraps the array under "data" (sometimes "template"/"templates").
                JsonElement root = doc.RootElement;
                JsonElement templates = FindArray(root, "data", "template", "templates");
                if (templates.ValueKind != JsonValueKind.Array)
                {
                    return list;
                }

                foreach (JsonElement t in templates.EnumerateArray())
                {
                    string? name = GetString(t, "template_name", "name", "elementName");
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    string language = GetString(t, "language", "languageCode", "language_code") ?? "en";
                    string? category = GetString(t, "category");
                    string? bodyText = GetString(t, "body", "template_body", "content");

                    list.Add(new WhatsAppTemplateInfo
                    {
                        Name = name!,
                        LanguageCode = language,
                        Category = category,
                        Body = bodyText,
                        ParameterCount = CountPlaceholders(bodyText),
                    });
                }
            }
            catch (JsonException)
            {
                // Unknown shape — treat as "no templates enumerable".
            }

            return list;
        }

        private static (string? templateId, string? status) ParseCreateTemplateResponse(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return (null, null);
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                JsonElement data = root.TryGetProperty("data", out JsonElement d) ? d : root;

                string? id = GetString(data, "id", "template_id", "templateId");
                string? status = GetString(data, "status", "template_status");
                return (id, status);
            }
            catch (JsonException)
            {
                return (null, null);
            }
        }

        private static JsonElement FindArray(JsonElement root, params string[] names)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                return root;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (string name in names)
                {
                    if (root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array)
                    {
                        return value;
                    }
                }
            }

            return default;
        }

        private static string? GetString(JsonElement element, params string[] names)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (string name in names)
            {
                if (element.TryGetProperty(name, out JsonElement value))
                {
                    return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
                }
            }

            return null;
        }

        private static string? ExtractMessage(string body) => GetTopLevelString(body, "message", "error");

        private static string? ExtractRequestId(string body) =>
            GetTopLevelString(body, "request_id", "requestId", "message");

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

                if (root.TryGetProperty("data", out JsonElement data))
                {
                    return GetString(data, names);
                }
            }
            catch (JsonException)
            {
                // Non-JSON body.
            }

            return null;
        }

        /// <summary>Counts distinct {{n}} placeholders in a template body.</summary>
        private static int CountPlaceholders(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return 0;
            }

            var seen = new HashSet<string>();
            foreach (System.Text.RegularExpressions.Match m in
                     System.Text.RegularExpressions.Regex.Matches(body, @"\{\{\s*(\d+)\s*\}\}"))
            {
                seen.Add(m.Groups[1].Value);
            }

            return seen.Count;
        }

        /// <summary>Builds the HEADER component for the draft's header type, or null for None.</summary>
        private static Dictionary<string, object?>? BuildHeaderComponent(WhatsAppTemplateDraft draft) => draft.HeaderType switch
        {
            WhatsAppHeaderType.Text => new Dictionary<string, object?>
            {
                ["type"] = "HEADER",
                ["format"] = "TEXT",
                ["text"] = draft.Header,
            },
            WhatsAppHeaderType.Media => new Dictionary<string, object?>
            {
                ["type"] = "HEADER",
                ["format"] = draft.HeaderMediaFormat,
                ["example"] = new Dictionary<string, object?>
                {
                    ["header_handle"] = new[] { draft.HeaderMediaHandle },
                },
            },
            WhatsAppHeaderType.Location => new Dictionary<string, object?>
            {
                ["type"] = "HEADER",
                ["format"] = "LOCATION",
            },
            _ => null,
        };

        /// <summary>Maps one validated button to the per-type BUTTONS component shape (Meta's own format, which MSG91 forwards as-is).</summary>
        private static Dictionary<string, object?> ToMsg91Button(WhatsAppTemplateButton button) => button.Type switch
        {
            WhatsAppButtonType.PhoneNumber => new Dictionary<string, object?>
            {
                ["type"] = "PHONE_NUMBER",
                ["text"] = button.Text,
                ["phone_number"] = button.PhoneNumber,
            },
            WhatsAppButtonType.Url => new Dictionary<string, object?>
            {
                ["type"] = "URL",
                ["text"] = button.Text,
                ["url"] = button.Url,
            },
            _ => new Dictionary<string, object?>
            {
                ["type"] = "QUICK_REPLY",
                ["text"] = button.Text,
            },
        };

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        private string ToMsg91Number(string number)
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
