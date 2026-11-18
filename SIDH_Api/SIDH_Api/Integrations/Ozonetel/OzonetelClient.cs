using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SIDH_Api.Integrations.Ozonetel
{
    /// <summary>
    /// Typed HttpClient for Ozonetel's AddCampaignBulkDataV4 endpoint.
    ///
    /// Three quirks of their contract are handled here so callers don't have to:
    ///   • the body is multipart/form-data, NOT JSON — the endpoint is PHP and reads
    ///     $_POST, which stays empty for a JSON body (every field then reads as
    ///     empty and the API replies "userName should not be empty");
    ///   • credentials travel as body fields (apiKey / userName), not headers;
    ///   • "bulkData" is itself a JSON string carried in one form field — a map of
    ///     column names plus an array of row arrays.
    /// </summary>
    public class OzonetelClient : IOzonetelClient
    {
        /// <summary>
        /// Column order for every row. These must be names Ozonetel itself recognises —
        /// arbitrary column names are not accepted — so the two personalized form URLs
        /// travel in their generic custom fields:
        ///   CustomFields1 = candidate URL (submissions recorded as Candidate)
        ///   CustomFields2 = agent URL     (submissions recorded as OzonetelAgent)
        /// Ozonetel's campaign then uses whichever fits: agents open CustomFields2 via
        /// screen pop, SMS/WhatsApp sends carry CustomFields1.
        /// "name" carries the candidate's name so agents and message templates can
        /// address them personally — the one piece of candidate PII, beyond the
        /// dialable number, that this app hands to the vendor.
        /// </summary>
        private static readonly string[] ColumnMap = { "PhoneNumber", "Name", "CustomFields1", "CustomFields2", "CustomFields3", "Action" };

        private readonly HttpClient _http;
        private readonly OzonetelSettings _settings;
        private readonly ILogger<OzonetelClient> _logger;

        public OzonetelClient(HttpClient http, IOptions<OzonetelSettings> settings, ILogger<OzonetelClient> logger)
        {
            _http = http;
            _settings = settings.Value;
            _logger = logger;
        }

        public bool IsConfigured =>
            !string.IsNullOrWhiteSpace(_settings.ApiKey) && !string.IsNullOrWhiteSpace(_settings.UserName);

        public int BatchSize => _settings.BatchSize > 0 ? Math.Min(_settings.BatchSize, 500) : 500;

        public async Task<OzonetelUploadResult> UploadBatchAsync(
            string ozonetelCampaignName,
            IReadOnlyList<OzonetelLead> leads,
            CancellationToken cancellationToken = default)
        {
            if (!IsConfigured)
            {
                return OzonetelUploadResult.Rejected(
                    "Ozonetel ApiKey/UserName are not configured.", leads.Count);
            }

            if (leads.Count == 0)
            {
                return OzonetelUploadResult.Rejected("No rows to upload.", 0);
            }

            // bulkData is serialized separately and embedded as a string value.
            string bulkData = JsonSerializer.Serialize(new
            {
                map = ColumnMap,
                data = leads
                    .Select(l => new[] { l.PhoneNumber, l.Name ?? string.Empty, l.CandidateUrl, l.AgentUrl, l.ReferenceId, "start" })
                    .ToArray(),
            });

            // Every value goes in as a multipart form field (equivalent to curl -F).
            using var form = new MultipartFormDataContent
            {
                { new StringContent(_settings.ApiKey), "apiKey" },
                { new StringContent(_settings.UserName), "userName" },
                { new StringContent(ozonetelCampaignName), "campaignName" },
                { new StringContent(bulkData), "bulkData" },
                // Re-pushing a campaign must not create duplicate leads.
                { new StringContent(_settings.CheckDuplicate ? "true" : "false"), "checkDuplicate" },
                // action:"start" is intentionally omitted — the Ozonetel operator
                // starts the campaign from their portal after reviewing the data.
            };

            string? callbackUrl = BuildCallbackUrl();
            if (!string.IsNullOrWhiteSpace(callbackUrl))
            {
                form.Add(new StringContent(callbackUrl), "callBackUrl");
            }

            try
            {
                using HttpResponseMessage response =
                    await _http.PostAsync(_settings.BulkUploadPath, form, cancellationToken);

                string body = await response.Content.ReadAsStringAsync(cancellationToken);
                (string? transactionId, string? status, string? message) = ParseUploadResponse(body);

                bool accepted = response.IsSuccessStatusCode
                    && !string.Equals(status, "failure", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(transactionId);

                if (!accepted)
                {
                    _logger.LogError(
                        "Ozonetel rejected a bulk upload of {Rows} row(s) to campaign {Campaign} (HTTP {Status}): {Body}",
                        leads.Count, ozonetelCampaignName, (int)response.StatusCode, body);
                    return OzonetelUploadResult.Rejected(message ?? body, leads.Count);
                }

                _logger.LogInformation(
                    "Ozonetel queued {Rows} row(s) for campaign {Campaign}; transaction {TransactionId} ({Message}).",
                    leads.Count, ozonetelCampaignName, transactionId, message);

                return OzonetelUploadResult.Accepted(transactionId, leads.Count);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Ozonetel bulk upload failed for campaign {Campaign} ({Rows} row(s)).",
                    ozonetelCampaignName, leads.Count);
                return OzonetelUploadResult.Rejected("Could not reach Ozonetel.", leads.Count);
            }
        }

        /// <summary>
        /// The public URL Ozonetel posts upload results to, with the shared secret
        /// attached. Null when no public base URL is configured.
        /// </summary>
        private string? BuildCallbackUrl()
        {
            string? baseUrl = _settings.CallbackBaseUrl?.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(baseUrl))
            {
                return null;
            }

            string url = $"{baseUrl}/api/webhooks/ozonetel/upload";
            return string.IsNullOrWhiteSpace(_settings.CallbackSecret)
                ? url
                : $"{url}?token={Uri.EscapeDataString(_settings.CallbackSecret)}";
        }

        /// <summary>Success looks like {"transactionId":"…","status":"success","message":"queued successfully"}.</summary>
        private static (string? TransactionId, string? Status, string? Message) ParseUploadResponse(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return (null, null, "Empty response.");
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;

                // Some responses nest the payload under "data".
                JsonElement source = root.TryGetProperty("data", out JsonElement data)
                                     && data.ValueKind == JsonValueKind.Object
                    ? data
                    : root;

                return (
                    GetString(source, "transactionId"),
                    GetString(source, "status"),
                    GetString(source, "message"));
            }
            catch (JsonException)
            {
                return (null, null, body);
            }
        }

        private static string? GetString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        }
    }
}
