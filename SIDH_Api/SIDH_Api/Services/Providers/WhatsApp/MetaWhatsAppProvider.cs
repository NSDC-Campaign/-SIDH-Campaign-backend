using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Real WhatsApp gateway backed by the Meta WhatsApp Cloud API (Graph API).
    /// Credentials come from the active CommunicationProvider row (ApiKey =
    /// AccessToken, ApiSecret = PhoneNumberId, BaseUrl = BusinessAccountId) when
    /// present, otherwise from the "MetaWhatsApp" config section. Selected when the
    /// active provider name (or WhatsApp:Provider) is "Meta".
    ///
    /// Test-account note: a Meta TEST number can only message numbers added to its
    /// recipient allow-list, and only pre-approved templates (e.g. hello_world)
    /// until your own templates pass review.
    /// </summary>
    public class MetaWhatsAppProvider : IWhatsAppProvider
    {
        public const string ProviderName = "Meta";

        private readonly MetaWhatsAppSettings _settings;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<MetaWhatsAppProvider> _logger;

        public MetaWhatsAppProvider(
            IOptions<MetaWhatsAppSettings> settings,
            IHttpClientFactory httpClientFactory,
            ILogger<MetaWhatsAppProvider> logger)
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
            string? accessToken = FirstNonEmpty(configuration?.ApiKey, _settings.AccessToken);
            string? phoneNumberId = FirstNonEmpty(configuration?.ApiSecret, _settings.PhoneNumberId);

            if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(phoneNumberId))
            {
                return WhatsAppProviderResult.Rejected("Meta AccessToken/PhoneNumberId is not configured.");
            }

            var template = new Dictionary<string, object?>
            {
                ["name"] = message.TemplateName,
                ["language"] = new Dictionary<string, string> { ["code"] = MetaLanguage(message.LanguageCode) },
            };

            if (message.Parameters.Count > 0)
            {
                template["components"] = new object[]
                {
                    new Dictionary<string, object?>
                    {
                        ["type"] = "body",
                        ["parameters"] = message.Parameters
                            .Select(p => new Dictionary<string, string> { ["type"] = "text", ["text"] = p ?? string.Empty })
                            .ToArray(),
                    },
                };
            }

            var payload = new Dictionary<string, object?>
            {
                ["messaging_product"] = "whatsapp",
                ["to"] = ToInternationalNumber(message.MobileNumber),
                ["type"] = "template",
                ["template"] = template,
            };

            try
            {
                using HttpClient client = CreateClient(accessToken);
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    $"{_settings.ApiVersion}/{phoneNumberId}/messages", payload, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);

                if (!response.IsSuccessStatusCode)
                {
                    string error = ParseGraphError(body);
                    _logger.LogError(
                        "Meta rejected WhatsApp message for ref {ReferenceId} (HTTP {Status}): {Error}\n  Template: {Template}, Parameters: {Parameters}",
                        message.ReferenceId, (int)response.StatusCode, error, message.TemplateName, message.Parameters);
                    return WhatsAppProviderResult.Rejected($"Meta error: {error}");
                }

                string? messageId = ParseMessageId(body);
                // Parameters are logged (transient Serilog output only, never the
                // WhatsAppLog table) so an auditor can verify exactly what was sent —
                // the rendered values carry candidate PII, which the DB never persists.
                _logger.LogInformation(
                    "Meta WhatsApp message accepted (ref {ReferenceId}); id {MessageId}.\n  Template: {Template}, Parameters: {Parameters}",
                    message.ReferenceId, messageId, message.TemplateName, message.Parameters);

                return new WhatsAppProviderResult
                {
                    Success = true,
                    ProviderMessageId = messageId,
                    Status = WhatsAppStatus.Sent,
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Meta WhatsApp send failed for ref {ReferenceId}.", message.ReferenceId);
                return WhatsAppProviderResult.Rejected("Meta WhatsApp send failed.");
            }
        }

        public Task<WhatsAppProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // The Cloud API reports sent/delivered/read/failed transitions via the
            // app's configured webhook, not a synchronous fetch-by-id call, so an
            // in-flight message stays "pending" here until a webhook reconciles it.
            return Task.FromResult(new WhatsAppProviderStatusResult { Status = WhatsAppStatus.Pending });
        }

        public async Task<IReadOnlyList<WhatsAppTemplateInfo>> GetTemplatesAsync(
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            string? accessToken = FirstNonEmpty(configuration?.ApiKey, _settings.AccessToken);
            string? wabaId = FirstNonEmpty(configuration?.BaseUrl, _settings.BusinessAccountId);

            if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(wabaId))
            {
                _logger.LogWarning("Meta template listing skipped: AccessToken/BusinessAccountId not configured.");
                return Array.Empty<WhatsAppTemplateInfo>();
            }

            try
            {
                using HttpClient client = CreateClient(accessToken);
                using HttpResponseMessage response = await client.GetAsync(
                    $"{_settings.ApiVersion}/{wabaId}/message_templates?fields=name,language,status,category,components&limit=100",
                    cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Meta template listing failed (HTTP {Status}): {Error}",
                        (int)response.StatusCode, ParseGraphError(body));
                    return Array.Empty<WhatsAppTemplateInfo>();
                }

                return ParseTemplates(body);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Meta template listing failed.");
                return Array.Empty<WhatsAppTemplateInfo>();
            }
        }

        public async Task<WhatsAppTemplateCreateResult> CreateTemplateAsync(
            WhatsAppTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            string? accessToken = FirstNonEmpty(configuration?.ApiKey, _settings.AccessToken);
            string? wabaId = FirstNonEmpty(configuration?.BaseUrl, _settings.BusinessAccountId);

            if (string.IsNullOrWhiteSpace(accessToken) || string.IsNullOrWhiteSpace(wabaId))
            {
                return WhatsAppTemplateCreateResult.Rejected("Meta AccessToken/BusinessAccountId is not configured.");
            }

            var components = new List<Dictionary<string, object?>>();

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
                bodyComponent["example"] = new Dictionary<string, object?>
                {
                    ["body_text"] = new[] { draft.Example.ToArray() },
                };
            }
            components.Add(bodyComponent);

            if (!string.IsNullOrWhiteSpace(draft.Footer))
            {
                components.Add(new Dictionary<string, object?>
                {
                    ["type"] = "FOOTER",
                    ["text"] = draft.Footer,
                });
            }

            if (draft.Buttons.Count > 0)
            {
                components.Add(new Dictionary<string, object?>
                {
                    ["type"] = "BUTTONS",
                    ["buttons"] = draft.Buttons.Select(ToMetaButton).ToArray(),
                });
            }

            var payload = new Dictionary<string, object?>
            {
                ["name"] = draft.Name,
                ["language"] = MetaLanguage(draft.LanguageCode),
                ["category"] = draft.Category,
                ["components"] = components,
            };

            try
            {
                using HttpClient client = CreateClient(accessToken);
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    $"{_settings.ApiVersion}/{wabaId}/message_templates", payload, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                if (!response.IsSuccessStatusCode)
                {
                    string error = ParseGraphError(body);
                    _logger.LogError("Meta template creation failed for {Template} (HTTP {Status}): {Error}",
                        draft.Name, (int)response.StatusCode, error);
                    return WhatsAppTemplateCreateResult.Rejected($"Meta error: {error}");
                }

                using JsonDocument doc = JsonDocument.Parse(body);
                string? id = GetString(doc.RootElement, "id");
                string? status = GetString(doc.RootElement, "status");

                _logger.LogInformation(
                    "Meta template {Template} submitted; id {TemplateId}, status {Status}.",
                    draft.Name, id, status);

                return WhatsAppTemplateCreateResult.Accepted(draft.Name, id, status);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Meta template creation request failed for {Template}.", draft.Name);
                return WhatsAppTemplateCreateResult.Rejected("Meta template creation failed.");
            }
        }

        // --------------------------------------------------------------- Helpers

        private HttpClient CreateClient(string accessToken)
        {
            HttpClient client = _httpClientFactory.CreateClient();
            client.BaseAddress = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            return client;
        }

        private static IReadOnlyList<WhatsAppTemplateInfo> ParseTemplates(string body)
        {
            var templates = new List<WhatsAppTemplateInfo>();

            using JsonDocument doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || data.ValueKind != JsonValueKind.Array)
            {
                return templates;
            }

            foreach (JsonElement item in data.EnumerateArray())
            {
                string? name = GetString(item, "name");
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string? bodyText = null;
                if (item.TryGetProperty("components", out JsonElement comps) && comps.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement comp in comps.EnumerateArray())
                    {
                        if (string.Equals(GetString(comp, "type"), "BODY", StringComparison.OrdinalIgnoreCase))
                        {
                            bodyText = GetString(comp, "text");
                            break;
                        }
                    }
                }

                templates.Add(new WhatsAppTemplateInfo
                {
                    Name = name,
                    LanguageCode = GetString(item, "language") ?? "en",
                    Category = GetString(item, "category"),
                    Body = bodyText,
                    ParameterCount = bodyText is null
                        ? 0
                        : Regex.Matches(bodyText, @"\{\{\s*\d+\s*\}\}").Count,
                });
            }

            return templates;
        }

        /// <summary>Success responses carry {"messages":[{"id":"wamid...."}]}.</summary>
        private static string? ParseMessageId(string body)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("messages", out JsonElement messages)
                    && messages.ValueKind == JsonValueKind.Array
                    && messages.GetArrayLength() > 0)
                {
                    return GetString(messages[0], "id");
                }
            }
            catch (JsonException)
            {
                // fall through
            }

            return null;
        }

        /// <summary>Graph errors carry {"error":{"message":"...","code":...}}.</summary>
        private static string ParseGraphError(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return "Empty response.";
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.TryGetProperty("error", out JsonElement error))
                {
                    string? message = GetString(error, "message");
                    string? code = GetString(error, "code");
                    return string.IsNullOrWhiteSpace(code) ? message ?? body : $"{message} (code {code})";
                }
            }
            catch (JsonException)
            {
                // fall through
            }

            return body;
        }

        private static string? GetString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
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

        /// <summary>Maps one validated button to Meta's per-type BUTTONS component shape.</summary>
        private static Dictionary<string, object?> ToMetaButton(WhatsAppTemplateButton button) => button.Type switch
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

        /// <summary>Meta expects hyphen-less locale codes like "en_US" or plain "en"/"hi".</summary>
        private static string MetaLanguage(string? languageCode) =>
            string.IsNullOrWhiteSpace(languageCode) ? "en" : languageCode.Trim().Replace('-', '_');

        /// <summary>Country code + national number, digits only (Cloud API accepts this form).</summary>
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
