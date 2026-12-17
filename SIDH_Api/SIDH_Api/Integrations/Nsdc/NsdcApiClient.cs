using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SIDH_Api.Integrations.Nsdc
{
    /// <summary>One candidate record from the API, every value as text (the API may send numbers or text).</summary>
    public sealed class NsdcRecord
    {
        public string? SchemeName { get; init; }
        public string? SubSchemeName { get; init; }
        public string? TrainingType { get; init; }
        public string? TcId { get; init; }
        public string? TcName { get; init; }
        public string? TpId { get; init; }
        public string? TpName { get; init; }
        public string? TcState { get; init; }
        public string? TcDistrict { get; init; }
        public string? QpCode { get; init; }
        public string? SectorName { get; init; }
        public string? JobRole { get; init; }
        public string? BatchId { get; init; }
        public string? TrackBatch { get; init; }
        public string? BatchStartDate { get; init; }
        public string? BatchEndDate { get; init; }
        public string? FirstCertifiedDate { get; init; }
        public string? CandidateId { get; init; }
        public string? CandidateName { get; init; }
        public string? CanState { get; init; }
        public string? CanStateId { get; init; }
        public string? Gender { get; init; }
        public string? Phone { get; init; }
    }

    /// <summary>One decrypted page of the API.</summary>
    public sealed class NsdcPage
    {
        public required IReadOnlyList<NsdcRecord> Records { get; init; }
        public int Page { get; init; }
        public int PageSize { get; init; }
        public int TotalRecords { get; init; }
        public int TotalPages { get; init; }
    }

    /// <summary>
    /// A failed call. The message never carries a key or personal data. <see cref="Retryable"/> is true for a timeout,
    /// a network error or a server error (5xx), which are worth trying again; false for a refused or bad request, or a
    /// response that cannot be decrypted, which will not fix themselves.
    /// </summary>
    public sealed class NsdcApiException : Exception
    {
        public NsdcApiException(string message, bool retryable, Exception? inner = null) : base(message, inner)
        {
            Retryable = retryable;
        }

        public bool Retryable { get; }
    }

    public interface INsdcApiClient
    {
        /// <summary>
        /// Fetches and decrypts one page of one scheme (page numbers start at 1): every state, or only the candidates whose
        /// own state (canState) is <paramref name="state"/>, as NSDC spells it (for example "UTTARAKHAND"). One state per call.
        /// With <paramref name="fromDate"/> and <paramref name="toDate"/>, only certificates issued in those dates (inclusive).
        /// </summary>
        Task<NsdcPage> FetchPageAsync(
            string scheme, string? state, DateOnly? fromDate, DateOnly? toDate, int page, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Calls POST pmkvyCertifiedCandidates with the x-secret-key header and decrypts the answer.
    /// A 200 response is { success, statusCode, message, encryptedData, iv }: encryptedData and iv are hex, the cipher is
    /// AES-256-CBC with PKCS7 padding, and the key is the UTF-8 bytes of the 32-character key. It decrypts to
    /// { data: [...], pagination: { page, pageSize, totalRecords, totalPages } }. Errors come back as plain JSON.
    /// The full and state syncs send no date filter (they read everything); "Sync by date" sends fromDate and toDate
    /// (yyyy-MM-dd, the certificate issue date).
    /// </summary>
    public sealed class NsdcApiClient : INsdcApiClient
    {
        private readonly HttpClient _http;
        private readonly IOptionsMonitor<NsdcApiSettings> _settings;

        public NsdcApiClient(HttpClient http, IOptionsMonitor<NsdcApiSettings> settings)
        {
            _http = http;
            _settings = settings;
        }

        public async Task<NsdcPage> FetchPageAsync(
            string scheme, string? state, DateOnly? fromDate, DateOnly? toDate, int page, CancellationToken cancellationToken = default)
        {
            // How the call is named in messages: "SP page 3", "SP UTTARAKHAND page 3", "SP 2026-11-01 to 2026-12-15 page 3".
            bool dated = fromDate is not null && toDate is not null;
            string label = string.IsNullOrWhiteSpace(state) ? scheme : $"{scheme} {state.Trim()}";
            if (dated)
            {
                label += $" {Iso(fromDate!.Value)} to {Iso(toDate!.Value)}";
            }

            // Read on every call, so changed keys are used without a restart.
            NsdcApiSettings settings = _settings.CurrentValue;
            if (settings.MissingSettings().Count > 0)
            {
                throw new NsdcApiException("The NSDC API is not configured: " + string.Join(", ", settings.MissingSettings()) + ".", false);
            }

            int pageSize = Math.Clamp(settings.PageSize, 1, 500);
            var fields = new Dictionary<string, object> { ["scheme"] = scheme };
            if (!string.IsNullOrWhiteSpace(state))
            {
                fields["state"] = state.Trim();
            }

            if (dated)
            {
                fields["fromDate"] = Iso(fromDate!.Value);
                fields["toDate"] = Iso(toDate!.Value);
            }

            fields["page"] = page;
            fields["pageSize"] = pageSize;
            string body = JsonSerializer.Serialize(fields);

            using var request = new HttpRequestMessage(HttpMethod.Post, settings.Url!.Trim())
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("x-secret-key", settings.SecretKey!.Trim());
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, settings.TimeoutSeconds)));

            HttpResponseMessage response;
            string text;
            try
            {
                response = await _http.SendAsync(request, timeout.Token);
                text = await response.Content.ReadAsStringAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new NsdcApiException($"The NSDC API did not answer within {settings.TimeoutSeconds} seconds ({label} page {page}).", true);
            }
            catch (HttpRequestException ex)
            {
                throw new NsdcApiException($"Could not reach the NSDC API ({label} page {page}): {ex.Message}", true, ex);
            }

            using (response)
            {
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    int code = (int)response.StatusCode;
                    throw new NsdcApiException(
                        $"The NSDC API answered {code} for {label} page {page}: {ErrorMessage(text, response)}",
                        retryable: code >= 500 || code == 429 || code == 408);
                }

                return ParseResponse(text, settings.AesKey!.Trim(), label, page);
            }
        }

        /// <summary>Reads a 200 response: checks success, decrypts, and reads the records and the paging block.</summary>
        public static NsdcPage ParseResponse(string responseText, string aesKey, string scheme, int page)
        {
            string? encrypted, iv;
            try
            {
                using JsonDocument outer = JsonDocument.Parse(responseText);
                JsonElement root = outer.RootElement;
                if (Find(root, "success") is JsonElement ok && ok.ValueKind == JsonValueKind.False)
                {
                    throw new NsdcApiException($"The NSDC API refused {scheme} page {page}: {ErrorMessage(responseText)}", false);
                }

                encrypted = Text(Find(root, "encryptedData"));
                iv = Text(Find(root, "iv"));
            }
            catch (JsonException ex)
            {
                throw new NsdcApiException($"The NSDC API sent a response that is not JSON ({scheme} page {page}).", true, ex);
            }

            if (string.IsNullOrWhiteSpace(encrypted) || string.IsNullOrWhiteSpace(iv))
            {
                throw new NsdcApiException($"The NSDC API response for {scheme} page {page} has no encryptedData or iv.", false);
            }

            string json = Decrypt(encrypted, iv, aesKey);

            try
            {
                using JsonDocument inner = JsonDocument.Parse(json);
                JsonElement root = inner.RootElement;
                var records = new List<NsdcRecord>();
                if (Find(root, "data") is JsonElement data && data.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in data.EnumerateArray())
                    {
                        if (item.ValueKind == JsonValueKind.Object)
                        {
                            records.Add(ReadRecord(item));
                        }
                    }
                }

                JsonElement? paging = Find(root, "pagination");
                return new NsdcPage
                {
                    Records = records,
                    Page = Int(paging, "page") ?? page,
                    PageSize = Int(paging, "pageSize") ?? records.Count,
                    TotalRecords = Int(paging, "totalRecords") ?? 0,
                    TotalPages = Int(paging, "totalPages") ?? 0,
                };
            }
            catch (JsonException ex)
            {
                throw new NsdcApiException($"The decrypted NSDC data for {scheme} page {page} is not valid JSON.", false, ex);
            }
        }

        /// <summary>AES-256-CBC, PKCS7; data and iv in hex; the key is the UTF-8 bytes of the 32-character key.</summary>
        public static string Decrypt(string hexData, string hexIv, string aesKey)
        {
            byte[] key = Encoding.UTF8.GetBytes(aesKey);
            if (key.Length != 32)
            {
                throw new NsdcApiException("NsdcApi:AesKey must be exactly 32 characters (32 bytes).", false);
            }

            try
            {
                byte[] iv = Convert.FromHexString(hexIv.Trim());
                byte[] data = Convert.FromHexString(hexData.Trim());
                using Aes aes = Aes.Create();
                aes.Key = key;
                return Encoding.UTF8.GetString(aes.DecryptCbc(data, iv, PaddingMode.PKCS7));
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
            {
                // A wrong or changed key shows up here: stop, rather than retrying the same failure.
                throw new NsdcApiException("Could not decrypt the NSDC API response. Check NsdcApi:AesKey; NSDC may have changed it.", false, ex);
            }
        }

        /// <summary>A date as the API expects it: yyyy-MM-dd.</summary>
        private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        private static NsdcRecord ReadRecord(JsonElement item) => new()
        {
            SchemeName = Text(Find(item, "schemeName")),
            SubSchemeName = Text(Find(item, "subSchemeName")),
            TrainingType = Text(Find(item, "trainingType")),
            TcId = Text(Find(item, "tcId")),
            TcName = Text(Find(item, "tcName")),
            TpId = Text(Find(item, "tpId")),
            TpName = Text(Find(item, "tpName")),
            TcState = Text(Find(item, "tcState")),
            TcDistrict = Text(Find(item, "tcDistrict")),
            QpCode = Text(Find(item, "qpCode")),
            SectorName = Text(Find(item, "sectorName")),
            JobRole = Text(Find(item, "jobRole")),
            BatchId = Text(Find(item, "batchId")),
            TrackBatch = Text(Find(item, "trackBatch")),
            BatchStartDate = Text(Find(item, "batchStartDate")),
            BatchEndDate = Text(Find(item, "batchEndDate")),
            FirstCertifiedDate = Text(Find(item, "firstCertifiedDate")),
            CandidateId = Text(Find(item, "candidateId")),
            CandidateName = Text(Find(item, "candidateName")),
            CanState = Text(Find(item, "canState")),
            CanStateId = Text(Find(item, "canStateId")),
            Gender = Text(Find(item, "gender")),
            Phone = Text(Find(item, "phone")),
        };

        /// <summary>A property by name, ignoring case.</summary>
        private static JsonElement? Find(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return property.Value;
                }
            }

            return null;
        }

        private static JsonElement? Find(JsonElement? element, string name) => element is JsonElement e ? Find(e, name) : null;

        /// <summary>Any value as trimmed text: a number keeps its digits exactly; null or empty is null.</summary>
        private static string? Text(JsonElement? value)
        {
            if (value is not JsonElement v)
            {
                return null;
            }

            string? text = v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Number => v.GetRawText(),
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => null,
            };

            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        private static int? Int(JsonElement? parent, string name) =>
            int.TryParse(Text(Find(parent, name)), out int n) ? n : null;

        /// <summary>The "message" of an error body, shortened; never the whole body.</summary>
        private static string ErrorMessage(string body)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                string? message = Text(Find(doc.RootElement, "message"));
                if (!string.IsNullOrWhiteSpace(message))
                {
                    return message.Length > 300 ? message[..300] : message;
                }
            }
            catch (JsonException)
            {
            }

            return "no message";
        }

        /// <summary>
        /// An error answer in words. NSDC's API answers errors in JSON with a "message"; anything else (an empty reply, or
        /// an HTML page from a firewall or load balancer in front of the API, as with a 403 from "awselb/2.0") is
        /// described by the server that sent it and the page title, so it is clear the API itself never saw the call.
        /// </summary>
        public static string ErrorMessage(string body, HttpResponseMessage response)
        {
            string message = ErrorMessage(body);
            if (message != "no message")
            {
                return message;
            }

            string server = string.Join(" ", response.Headers.Server.Select(s => s.ToString())).Trim();
            string? type = response.Content.Headers.ContentType?.MediaType;
            string reply = string.IsNullOrWhiteSpace(body)
                ? "an empty reply"
                : HtmlTitle(body) is string title ? $"an HTML page \"{title}\"" : $"a {type ?? "non-JSON"} reply";
            string from = server.Length > 0 ? $" from server \"{Cut(server, 60)}\"" : "";
            string meaning = (int)response.StatusCode is >= 400 and < 500
                ? "The API itself did not answer: a firewall or load balancer in front of it refused the call (for example because of this server's IP address)."
                : "The API itself did not answer: a load balancer in front of it did, so NSDC's API may be down or overloaded.";
            return $"no message; {reply}{from}. {meaning}";
        }

        /// <summary>The text of an HTML page's &lt;title&gt;, shortened; null when there is none.</summary>
        private static string? HtmlTitle(string body)
        {
            System.Text.RegularExpressions.Match m = System.Text.RegularExpressions.Regex.Match(
                body, "<title>\\s*([^<]{1,200}?)\\s*</title>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            return m.Success ? Cut(m.Groups[1].Value, 80) : null;
        }

        private static string Cut(string text, int max) => text.Length > max ? text[..max] : text;
    }
}
