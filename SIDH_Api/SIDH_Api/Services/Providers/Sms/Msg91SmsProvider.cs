using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services.Providers.Msg91;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Real SMS gateway backed by MSG91 (Flow API v5). Credentials come from the
    /// active CommunicationProvider row (ApiKey = AuthKey, ApiSecret = Flow/template
    /// id, BaseUrl = sender id) when present, otherwise from the "Msg91" config
    /// section. Selected when the active provider name (or Sms:Provider) is "MSG91".
    /// The message body is delivered through the configured DLT flow as a single
    /// flow variable (Msg91:Sms:BodyVariable).
    /// </summary>
    public class Msg91SmsProvider : ISmsProvider
    {
        public const string ProviderName = "MSG91";

        private readonly Msg91Settings _settings;
        private readonly IHttpClientFactory _httpClientFactory;
        private readonly ILogger<Msg91SmsProvider> _logger;

        public Msg91SmsProvider(
            IOptions<Msg91Settings> settings,
            IHttpClientFactory httpClientFactory,
            ILogger<Msg91SmsProvider> logger)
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
            string? authKey = FirstNonEmpty(configuration?.ApiKey, _settings.AuthKey);
            // A per-template flow id (message.TemplateId) wins over the DB row and the
            // globally configured flow, so registered templates send through their own flow.
            string? templateId = FirstNonEmpty(message.TemplateId, configuration?.ApiSecret, _settings.Sms.TemplateId);
            string? senderId = FirstNonEmpty(configuration?.BaseUrl, _settings.Sms.SenderId);

            if (string.IsNullOrWhiteSpace(authKey))
            {
                return SmsProviderResult.Rejected("MSG91 AuthKey is not configured.");
            }

            if (string.IsNullOrWhiteSpace(templateId))
            {
                return SmsProviderResult.Rejected("A MSG91 DLT Flow/template id is not configured.");
            }

            var payload = new Dictionary<string, object?>
            {
                ["template_id"] = templateId,
                ["short_url"] = "0",
                ["recipients"] = new[]
                {
                    new Dictionary<string, string?>
                    {
                        ["mobiles"] = ToMsg91Number(message.MobileNumber),
                        [_settings.Sms.BodyVariable] = message.Message,
                    },
                },
            };

            if (!string.IsNullOrWhiteSpace(senderId))
            {
                payload["sender"] = senderId;
            }

            try
            {
                using HttpClient client = CreateClient(authKey);
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    _settings.Sms.SendPath, payload, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                (bool ok, string? requestId, string? error) = ParseFlowResponse(body);

                if (!response.IsSuccessStatusCode || !ok)
                {
                    _logger.LogError(
                        "MSG91 rejected SMS for ref {ReferenceId} (HTTP {Status}): {Error}\n  Body: {Body}",
                        message.ReferenceId, (int)response.StatusCode, error ?? body, message.Message);
                    return SmsProviderResult.Rejected($"MSG91 error: {error ?? body}");
                }

                // Message text is logged (transient Serilog output only, never the
                // Smslog table) so an auditor can verify exactly what was sent —
                // the rendered body carries candidate PII (name, etc.), which this
                // app's database is deliberately never allowed to persist.
                _logger.LogInformation(
                    "MSG91 SMS accepted (ref {ReferenceId}); request id {RequestId}.\n  Body: {Body}",
                    message.ReferenceId, requestId, message.Message);

                return new SmsProviderResult
                {
                    Success = true,
                    ProviderMessageId = requestId,
                    Status = SmsStatus.Sent,
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "MSG91 send failed for ref {ReferenceId}.", message.ReferenceId);
                return SmsProviderResult.Rejected("MSG91 send failed.");
            }
        }

        public Task<SmsProviderStatusResult> GetStatusAsync(
            string providerMessageId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // MSG91 reports final delivery asynchronously via its Delivery Report
            // webhook rather than a synchronous fetch-by-id call, so an in-flight
            // message stays "pending" here until the webhook reconciles it. Wire the
            // MSG91 DLR callback to an endpoint that updates the Smslog to surface
            // Delivered/Failed transitions.
            return Task.FromResult(new SmsProviderStatusResult { Status = SmsStatus.Pending });
        }

        public async Task<SmsProviderTemplateResult> CreateTemplateAsync(
            SmsProviderTemplateDraft draft,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            string? authKey = FirstNonEmpty(configuration?.ApiKey, _settings.AuthKey);
            if (string.IsNullOrWhiteSpace(authKey))
            {
                return SmsProviderTemplateResult.Rejected("MSG91 AuthKey is not configured.");
            }

            // MSG91 addTemplate registers DLT-approved content and returns a template
            // (flow) id used by the send API. Field names follow the documented v5
            // shape; adjust here if your account's addTemplate contract differs.
            var payload = new Dictionary<string, object?>
            {
                ["template_name"] = draft.Name,
                ["template"] = draft.Content,
            };

            string? sender = FirstNonEmpty(draft.SenderId, _settings.Sms.SenderId);
            if (!string.IsNullOrWhiteSpace(sender))
            {
                payload["sender_id"] = sender;
            }

            if (!string.IsNullOrWhiteSpace(draft.DltTemplateId))
            {
                payload["dlt_template_id"] = draft.DltTemplateId;
            }

            try
            {
                using HttpClient client = CreateClient(authKey);
                using HttpResponseMessage response = await client.PostAsJsonAsync(
                    _settings.Sms.AddTemplatePath, payload, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                (string? templateId, string? status, string? error) = ParseAddTemplateResponse(body);

                if (!response.IsSuccessStatusCode || string.IsNullOrWhiteSpace(templateId))
                {
                    _logger.LogError(
                        "MSG91 addTemplate failed for {Template} (HTTP {Status}): {Error}",
                        draft.Name, (int)response.StatusCode, error ?? body);
                    return SmsProviderTemplateResult.Rejected($"MSG91 error: {error ?? body}");
                }

                _logger.LogInformation(
                    "MSG91 template {Template} registered; template id {TemplateId}, status {Status}.",
                    draft.Name, templateId, status);

                return SmsProviderTemplateResult.Accepted(templateId!, status);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "MSG91 addTemplate request failed for {Template}.", draft.Name);
                return SmsProviderTemplateResult.Rejected("MSG91 template registration failed.");
            }
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>
        /// MSG91 addTemplate returns the new template id (under "data"/"template_id"
        /// on success) or an error under "message". Probes the common field names.
        /// </summary>
        private static (string? templateId, string? status, string? error) ParseAddTemplateResponse(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return (null, null, "Empty response.");
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                JsonElement data = root.TryGetProperty("data", out JsonElement d) ? d : root;

                string? templateId = GetString(data, "template_id", "templateId", "id")
                                     ?? GetString(root, "template_id", "templateId");
                string? status = GetString(data, "status", "template_status") ?? GetString(root, "status");
                string? type = GetString(root, "type");

                if (string.IsNullOrWhiteSpace(templateId) && string.Equals(type, "error", StringComparison.OrdinalIgnoreCase))
                {
                    return (null, null, GetString(root, "message") ?? body);
                }

                return (templateId, status, GetString(root, "message"));
            }
            catch (JsonException)
            {
                return (null, null, body);
            }
        }

        private static string? GetString(JsonElement element, params string[] names)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (string name in names)
            {
                if (element.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null)
                {
                    return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
                }
            }

            return null;
        }

        private HttpClient CreateClient(string authKey)
        {
            HttpClient client = _httpClientFactory.CreateClient();
            client.BaseAddress = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            client.DefaultRequestHeaders.Remove("authkey");
            client.DefaultRequestHeaders.Add("authkey", authKey);
            return client;
        }

        /// <summary>
        /// MSG91 flow responses look like {"message":"&lt;requestId&gt;","type":"success"}
        /// on success and {"message":"&lt;error&gt;","type":"error"} on failure.
        /// </summary>
        private static (bool ok, string? requestId, string? error) ParseFlowResponse(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return (false, null, "Empty response.");
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;

                string? type = root.TryGetProperty("type", out JsonElement t) ? t.GetString() : null;
                string? messageValue = root.TryGetProperty("message", out JsonElement m) ? m.GetString() : null;

                bool ok = string.Equals(type, "success", StringComparison.OrdinalIgnoreCase);
                return ok ? (true, messageValue, null) : (false, null, messageValue ?? body);
            }
            catch (JsonException)
            {
                return (false, null, body);
            }
        }

        private static string? FirstNonEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));

        /// <summary>
        /// Normalises a number to MSG91's expected form: country code + national
        /// number, digits only, no leading '+' or zeros.
        /// </summary>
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
