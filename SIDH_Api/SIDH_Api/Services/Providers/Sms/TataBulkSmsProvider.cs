using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// The Tata Tele login token, shared by the whole server. Tata does not say how long one lasts, so it is used until
    /// it is refused and then replaced.
    /// </summary>
    public sealed class TataBulkTokenCache
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public string? Token { get; set; }
    }

    /// <summary>
    /// One approved template on Tata Tele's list, its text as Tata writes it ($1, $2). <c>Language</c> comes from the name
    /// (see SmsTemplateLanguageRule); null when the name gives none, and then it cannot be used.
    /// </summary>
    public sealed record TataTemplate(string DltTemplateId, string? Language, string Name, string Text);

    /// <summary><c>Complete</c> is false when Tata gave only part of its list.</summary>
    public sealed record TataTemplates(IReadOnlyList<TataTemplate> Templates, bool Complete, int Total);

    /// <summary>
    /// Bulk SMS through Tata Tele: log in, then upload one Excel file (the numbers and the values of the DLT template's
    /// variables). Every upload becomes a separate campaign on the Tata Tele portal and gets one ID; there is no ID per
    /// person, no delivery report and no way to stop it afterwards.
    /// </summary>
    public sealed partial class TataBulkSmsProvider : IBulkSmsProvider
    {
        public const string ProviderName = "TataBulk";

        public const string LoginPath = "api/v2/accounts/users/login";
        public const string TemplatesPath = "api/v1/sms/templates";
        public const string SendPath = "api/v1/campaigns/sms/template/inline/send";

        private const string XlsxType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        private readonly TataBulkSmsSettings _settings;
        private readonly IHttpClientFactory _clients;
        private readonly TataBulkTokenCache _tokens;
        private readonly ILogger<TataBulkSmsProvider> _logger;

        public TataBulkSmsProvider(
            IOptions<TataBulkSmsSettings> settings,
            IHttpClientFactory clients,
            TataBulkTokenCache tokens,
            ILogger<TataBulkSmsProvider> logger)
        {
            _settings = settings.Value;
            _clients = clients;
            _tokens = tokens;
            _logger = logger;
        }

        public string Name => ProviderName;

        public int PeoplePerFile => _settings.EffectivePeoplePerFile;

        public int SmallStatePeople => _settings.EffectiveSmallStatePeople;

        public long MaxFileBytes => _settings.EffectiveMaxFileBytes;

        // The upload, twice at most (a refused token), each with a login.
        public TimeSpan UploadTimeout => 2 * (_settings.UploadTimeout + _settings.CallTimeout);

        public string? SetupProblem => _settings.Missing();

        // ------------------------------------------------------------------ files

        /// <summary>The approved templates, for the campaign form. <c>Error</c> says in plain words why there is no list.</summary>
        public async Task<(TataTemplates? List, string? Error)> ListTemplatesAsync(CancellationToken cancellationToken = default)
        {
            (string? body, string? error) = await GetTemplateListAsync(cancellationToken);
            if (body is null)
            {
                return (null, error);
            }

            return ReadTemplates(body) is { } list
                ? (list, null)
                : (null, "Tata Tele's list of SMS templates could not be read.");
        }

        /// <summary>The answer of the template list call, or why there is none. No file is ever sent here.</summary>
        private async Task<(string? Body, string? Error)> GetTemplateListAsync(CancellationToken cancellationToken)
        {
            if (SetupProblem is { } missing)
            {
                return (null, missing);
            }

            HttpStatusCode? status;
            string body;
            string? error;
            try
            {
                (status, body, error) = await WithTokenAsync(
                    () => new HttpRequestMessage(HttpMethod.Get, TemplatesPath), _settings.CallTimeout, cancellationToken);
            }
            catch (UncertainException)
            {
                // Only the template list: no file has been sent.
                return (null, "Tata Tele did not answer when asked for its SMS templates. Nothing was sent.");
            }

            if (error is not null)
            {
                return (null, error);
            }

            if (status is not HttpStatusCode.OK)
            {
                return (null, $"Tata Tele did not give the list of SMS templates (HTTP {(int)status!}).");
            }

            return (body, null);
        }

        public async Task<(BulkSmsTemplate? Template, string? Error)> CheckTemplateAsync(
            BulkSmsTemplate template, CancellationToken cancellationToken = default)
        {
            (string? body, string? error) = await GetTemplateListAsync(cancellationToken);
            if (body is null)
            {
                return (null, error);
            }

            (bool found, bool complete, string? text) = FindTemplate(body, template.DltTemplateId, template.Text);
            if (!found)
            {
                if (complete)
                {
                    return (null, $"Tata Tele has no approved SMS template with the DLT template ID {template.DltTemplateId}. "
                        + "Choose a template from Tata Tele's list on the campaign.");
                }

                // Only part of the list came back, so nothing is known about this one. Tata checks it again on the upload.
                _logger.LogWarning("DLT template {DltTemplateId} is not on the first page of Tata Tele's template list; it could not be checked.",
                    template.DltTemplateId);
                return (template, null);
            }

            if (string.IsNullOrWhiteSpace(text))
            {
                return (template, null);
            }

            // The words must be the approved ones. Spaces may differ on our screen; what is sent is always Tata's own text.
            if (!SameText(text, template.Text))
            {
                return (null, "The SMS template's text here is not the same as the text approved at Tata Tele. "
                    + $"Approved text: \"{Squeeze(text)}\". Open the campaign with Edit to load it again, then send.");
            }

            return (template with { Text = text }, null);
        }

        public async Task<BulkSmsResult> SendFileAsync(
            BulkSmsTemplate template, byte[] file, string fileName, CancellationToken cancellationToken = default)
        {
            if (SetupProblem is { } missing)
            {
                return new BulkSmsResult(BulkSmsOutcome.NotSent, Error: missing);
            }

            HttpRequestMessage Build() => new(HttpMethod.Post, SendPath)
            {
                Content = Form(file, fileName,
                    ("SenderAddr", _settings.SenderAddr!.Trim()), ("msg", template.Text),
                    ("cusTemplateId", template.DltTemplateId), ("peId", _settings.PeId!.Trim())),
            };

            BulkSmsResult result = await UploadAsync(Build, cancellationToken);
            if (result.Outcome == BulkSmsOutcome.Accepted)
            {
                _logger.LogInformation("Tata Tele accepted {File} ({Kb} KB) as campaign {CampaignId}.", fileName, file.Length / 1024, result.ProviderCampaignId);
            }
            else
            {
                _logger.LogError("Tata Tele upload of {File} ({Kb} KB): {Outcome}. {Error}", fileName, file.Length / 1024, result.Outcome, result.Error);
            }

            return result;
        }

        /// <summary>
        /// The upload, laid out exactly as Postman and browsers do. .NET's own way adds a second file name (filename*) with
        /// the quote marks inside it, which many servers prefer: they then see a file ending in .xlsx" and refuse it.
        /// </summary>
        private static MultipartFormDataContent Form(byte[] file, string fileName, params (string Name, string Value)[] fields)
        {
            string boundary = "----SidhUpload" + Guid.NewGuid().ToString("N");
            var form = new MultipartFormDataContent(boundary);
            form.Headers.Remove("Content-Type");
            form.Headers.TryAddWithoutValidation("Content-Type", $"multipart/form-data; boundary={boundary}");

            foreach ((string name, string value) in fields)
            {
                var text = new ByteArrayContent(Encoding.UTF8.GetBytes(value));
                text.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{name}\"");
                form.Add(text);
            }

            var data = new ByteArrayContent(file);
            data.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"dataFile\"; filename=\"{fileName}\"");
            data.Headers.ContentType = new MediaTypeHeaderValue(XlsxType);
            form.Add(data);
            return form;
        }

        private async Task<BulkSmsResult> UploadAsync(Func<HttpRequestMessage> build, CancellationToken cancellationToken)
        {
            HttpStatusCode? status;
            string body;
            string? error;
            try
            {
                (status, body, error) = await WithTokenAsync(build, _settings.UploadTimeout, cancellationToken);
            }
            catch (UncertainException ex)
            {
                return new BulkSmsResult(BulkSmsOutcome.Unknown, Error: ex.Message);
            }

            if (error is not null)
            {
                return new BulkSmsResult(BulkSmsOutcome.NotSent, Error: error);
            }

            int code = (int)status!;
            if (code is >= 200 and < 300)
            {
                return ReadString(body, "campaignId", "jobId") is { } id
                    ? new BulkSmsResult(BulkSmsOutcome.Accepted, id)
                    : new BulkSmsResult(BulkSmsOutcome.Unknown, Error: "Tata Tele answered the upload without a campaign ID.");
            }

            string detail = Reason(body) is { } text ? $": {text}" : ", and gave no reason.";

            // A server error or a gateway timeout can come after the file was taken in.
            return code >= 500 || status == HttpStatusCode.RequestTimeout
                ? new BulkSmsResult(BulkSmsOutcome.Unknown, Error: $"Tata Tele answered the upload with an error (HTTP {code}){detail}")
                : new BulkSmsResult(BulkSmsOutcome.NotSent, Error: $"Tata Tele refused the file (HTTP {code}){detail}");
        }

        // ------------------------------------------------------------------ one message (single send, retry)

        /// <summary>One person's SMS, sent as a file of one row. It becomes its own campaign on the Tata Tele portal.</summary>
        public async Task<SmsProviderResult> SendAsync(
            SmsProviderMessage message, CommunicationProvider? configuration, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(message.TemplateText) || message.TemplateValues is null)
            {
                return SmsProviderResult.Halted("Tata Tele sends only DLT-approved templates. Choose the SMS templates on the campaign.");
            }

            if (string.IsNullOrWhiteSpace(message.DltTemplateId))
            {
                return SmsProviderResult.Halted($"The SMS template has no DLT template ID for language '{message.Language}'.");
            }

            if (SmsTemplateLanguageRule.TextProblem(message.Language ?? "en", VariablePattern().Replace(message.TemplateText, " ")) is { } wrongLetters)
            {
                return SmsProviderResult.Halted($"The SMS template cannot be used: {wrongLetters}.");
            }

            if (ToBulkNumber(message.MobileNumber) is not { } number)
            {
                return SmsProviderResult.Rejected("Not a valid Indian mobile number.");
            }

            if (message.TemplateValues.Any(string.IsNullOrWhiteSpace))
            {
                return SmsProviderResult.Rejected("One of the message's values is empty for this candidate.");
            }

            (BulkSmsTemplate? template, string? problem) = await CheckTemplateAsync(
                new BulkSmsTemplate(message.DltTemplateId.Trim(), ToTataText(message.TemplateText), message.Language ?? "en"), cancellationToken);
            if (template is null)
            {
                return SmsProviderResult.Halted(problem!);
            }

            byte[] file;
            using (var writer = new SmsFileWriter())
            {
                writer.AddRow(number, message.TemplateValues);
                file = writer.Finish();
            }

            BulkSmsResult result = await SendFileAsync(template, file, "single.xlsx", cancellationToken);
            return result.Outcome switch
            {
                BulkSmsOutcome.Accepted => SmsProviderResult.Accepted(result.ProviderCampaignId!),
                BulkSmsOutcome.Unknown => SmsProviderResult.Uncertain(
                    $"{result.Error} It may have been sent: check the Tata Tele portal before sending again."),
                _ => SmsProviderResult.Halted(SmsGatewayBusy.Explain(result.Error ?? "Tata Tele did not accept the SMS.")),
            };
        }

        /// <summary>Tata Tele reports nothing after the upload, so a message stays "Sent".</summary>
        public Task<SmsProviderStatusResult> GetStatusAsync(
            string providerMessageId, CommunicationProvider? configuration, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SmsProviderStatusResult { Status = SmsStatus.Sent });

        public Task<SmsProviderTemplateResult> CreateTemplateAsync(
            SmsProviderTemplateDraft draft, CommunicationProvider? configuration, CancellationToken cancellationToken = default) =>
            Task.FromResult(SmsProviderTemplateResult.Rejected(
                "Add and approve the template on the Tata Tele portal, then enter its DLT template ID on the template's language."));

        // ------------------------------------------------------------------ calls

        /// <summary>The connection broke or the time ran out after the request may have reached Tata Tele.</summary>
        private sealed class UncertainException(string message) : Exception(message);

        /// <summary>
        /// Makes a call with the login token. A refused token (401, or 403 as some gateways answer) is replaced once and
        /// the call made again: a refused call did nothing. <c>Error</c> is set when the call certainly did nothing.
        /// </summary>
        private async Task<(HttpStatusCode? Status, string Body, string? Error)> WithTokenAsync(
            Func<HttpRequestMessage> build, TimeSpan timeout, CancellationToken cancellationToken)
        {
            for (int attempt = 1; ; attempt++)
            {
                (string? token, string? loginError) = await GetTokenAsync(cancellationToken);
                if (token is null)
                {
                    return (null, string.Empty, loginError);
                }

                using HttpRequestMessage request = build();
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                (HttpStatusCode? status, string body, string? error) = await CallAsync(request, timeout, cancellationToken);
                if (status is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                {
                    return (status, body, error);
                }

                await ForgetTokenAsync(token, cancellationToken);
                if (attempt == 2)
                {
                    return (null, body, $"Tata Tele did not accept the login for this call (HTTP {(int)status}).");
                }
            }
        }

        private async Task<(string? Token, string? Error)> GetTokenAsync(CancellationToken cancellationToken)
        {
            await _tokens.Gate.WaitAsync(cancellationToken);
            try
            {
                if (_tokens.Token is not null)
                {
                    return (_tokens.Token, null);
                }

                using var request = new HttpRequestMessage(HttpMethod.Post, LoginPath)
                {
                    Content = JsonContent.Create(new { clientId = _settings.ClientId!.Trim(), secret = _settings.Secret!.Trim() }),
                };

                HttpStatusCode? status;
                string body;
                string? error;
                try
                {
                    (status, body, error) = await CallAsync(request, _settings.CallTimeout, cancellationToken);
                }
                catch (UncertainException)
                {
                    // Only the login: no file has been sent.
                    return (null, "Tata Tele did not answer the login. Nothing was sent.");
                }

                if (error is not null)
                {
                    return (null, error);
                }

                // The body is never logged or shown: on success it carries the token.
                if ((int)status! is < 200 or >= 300)
                {
                    return (null, $"Tata Tele refused the login (HTTP {(int)status}). Check TataBulkSms__ClientId and TataBulkSms__Secret.");
                }

                if (ReadString(body, "access_token", "accessToken") is not { } token)
                {
                    return (null, "Tata Tele's login answer had no access token.");
                }

                _tokens.Token = token;
                return (token, null);
            }
            finally
            {
                _tokens.Gate.Release();
            }
        }

        private async Task ForgetTokenAsync(string token, CancellationToken cancellationToken)
        {
            await _tokens.Gate.WaitAsync(cancellationToken);
            try
            {
                // Another call may have logged in again already.
                if (_tokens.Token == token)
                {
                    _tokens.Token = null;
                }
            }
            finally
            {
                _tokens.Gate.Release();
            }
        }

        private async Task<(HttpStatusCode? Status, string Body, string? Error)> CallAsync(
            HttpRequestMessage request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            using HttpClient client = _clients.CreateClient(ProviderName);
            client.BaseAddress = new Uri(_settings.BaseUrl.TrimEnd('/') + "/");
            client.Timeout = Timeout.InfiniteTimeSpan;
            using var time = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            time.CancelAfter(timeout);
            try
            {
                using HttpResponseMessage response = await client.SendAsync(request, time.Token);
                string body = await response.Content.ReadAsStringAsync(time.Token);
                return (response.StatusCode, body, null);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new UncertainException($"Tata Tele did not answer within {timeout.TotalSeconds:N0} seconds.");
            }
            catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.NameResolutionError
                                                      or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError)
            {
                // No connection was made, so nothing reached Tata Tele.
                _logger.LogError(ex, "Tata Tele SMS could not be reached.");
                return (null, string.Empty, "Tata Tele could not be reached. Nothing was sent.");
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException)
            {
                _logger.LogError(ex, "The connection to Tata Tele SMS broke.");
                throw new UncertainException("The connection to Tata Tele broke before it answered.");
            }
        }

        // ------------------------------------------------------------------ pure helpers (tested)

        /// <summary>Our {{FormLink}} text as Tata writes it: the variables become $1, $2, ... in the order they appear.</summary>
        public static string ToTataText(string content)
        {
            int n = 0;
            return VariablePattern().Replace(content, _ => "$" + (++n).ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Tata's text as we keep it: its one value ($1) is the candidate's form link. With none or several values the text
        /// stays as it is, because only a person can say what each value is (see <see cref="TextProblem"/>).
        /// </summary>
        public static string ToOurText(string tataText) =>
            ValuePattern().Count(tataText) == 1
                ? ValuePattern().Replace(tataText, "{{" + TemplateVariables.FormLink + "}}").Trim()
                : tataText.Trim();

        /// <summary>Why a text we keep cannot be sent in this language, in plain words; null when it can.</summary>
        public static string? TextProblem(string content, string language)
        {
            // The {{variables}} are Latin letters of ours, not part of the message.
            if (SmsTemplateLanguageRule.TextProblem(language, VariablePattern().Replace(content, " ")) is { } wrongLetters)
            {
                return wrongLetters;
            }

            int values = ValuePattern().Count(content);
            return values > 0 ? $"it has {values} values to fill in, and only the form link can be filled in"
                : VariablePattern().IsMatch(content) ? null
                : "it has no place for the form link";
        }

        /// <summary>The same words; spaces may differ.</summary>
        public static bool SameText(string a, string b) => string.Equals(Squeeze(a), Squeeze(b), StringComparison.Ordinal);

        /// <summary>
        /// Tata's template list: the approved ones (status 1) with a DLT template ID and a text. Tata's own language label
        /// is always "en", so the name gives the language. Null when it is not a list.
        /// </summary>
        public static TataTemplates? ReadTemplates(string body)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("rows", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array)
                {
                    return null;
                }

                var found = new List<TataTemplate>();
                foreach (JsonElement row in rows.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object))
                {
                    bool approved = !row.TryGetProperty("status", out JsonElement status)
                                    || status.ValueKind != JsonValueKind.Number || !status.TryGetInt32(out int code) || code == 1;
                    if (!approved || Text(row, "dltTemplateId")?.Trim() is not { Length: > 0 } id
                        || !row.TryGetProperty("TemplateMsgs", out JsonElement messages) || messages.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    List<string> texts = messages.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object)
                        .Select(m => Text(m, "message")).OfType<string>().Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                    if (texts.Count == 0 || found.Any(f => f.DltTemplateId == id))
                    {
                        continue;
                    }

                    string name = Text(row, "name")?.Trim() is { Length: > 0 } tataName ? tataName : id;
                    string? language = SmsTemplateLanguageRule.FromName(name);
                    string text = (language is null ? null
                        : texts.FirstOrDefault(t => SmsTemplateLanguageRule.TextProblem(language, t) is null)) ?? texts[0];
                    found.Add(new TataTemplate(id, language, name, text));
                }

                int given = rows.GetArrayLength();
                int total = doc.RootElement.TryGetProperty("totalTemplates", out JsonElement all) && all.ValueKind == JsonValueKind.Number && all.TryGetInt32(out int n) ? n : given;
                return new TataTemplates(found, given >= total, total);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>The 12 digits Tata wants (91 and an Indian mobile number), or null when it is not one.</summary>
        public static string? ToBulkNumber(string? number)
        {
            string digits = new((number ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
            digits = digits.TrimStart('0');
            if (digits.Length == 12 && digits.StartsWith("91", StringComparison.Ordinal))
            {
                digits = digits[2..];
            }

            return digits.Length == 10 && digits[0] is >= '6' and <= '9' ? "91" + digits : null;
        }

        /// <summary>
        /// Looks a DLT template ID up in Tata's template list. <c>Complete</c> is false when the answer holds only part of
        /// the list, so "not found" proves nothing. With several texts under one ID, the one like <paramref name="ourText"/>
        /// is given: Tata's language labels cannot be used to choose.
        /// </summary>
        public static (bool Found, bool Complete, string? Text) FindTemplate(string body, string dltTemplateId, string ourText)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("rows", out JsonElement rows) || rows.ValueKind != JsonValueKind.Array)
                {
                    return (false, false, null);
                }

                foreach (JsonElement row in rows.EnumerateArray())
                {
                    if (row.ValueKind != JsonValueKind.Object || Text(row, "dltTemplateId")?.Trim() != dltTemplateId)
                    {
                        continue;
                    }

                    if (!row.TryGetProperty("TemplateMsgs", out JsonElement messages) || messages.ValueKind != JsonValueKind.Array)
                    {
                        return (true, true, null);
                    }

                    List<string> texts = messages.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object)
                        .Select(m => Text(m, "message")).OfType<string>().Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                    return (true, true, texts.FirstOrDefault(t => SameText(t, ourText)) ?? texts.FirstOrDefault());
                }

                bool complete = doc.RootElement.TryGetProperty("totalTemplates", out JsonElement total)
                                && total.TryGetInt32(out int count) && rows.GetArrayLength() >= count;
                return (false, complete, null);
            }
            catch (JsonException)
            {
                return (false, false, null);
            }
        }

        private static string Squeeze(string text) => SpacePattern().Replace(text, " ").Trim();

        private static string? Text(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        /// <summary>
        /// Why Tata Tele refused, in its own words: its message, or else the whole answer (it may be a list or plain text).
        /// Mobile numbers and link codes are taken out, because this is saved, shown and logged. Null when it said nothing.
        /// </summary>
        public static string? Reason(string body)
        {
            string text = Squeeze(MessageOf(body) ?? body);
            if (text.Length == 0 || text is "{}" or "[]" or "null")
            {
                return null;
            }

            text = LinkCodePattern().Replace(MobilePattern().Replace(text, "(number)"), "$1(code)");
            return text.Length > 300 ? text[..300] : text;
        }

        /// <summary>The answer's message, when it is plain text. A list or an object is left to be shown whole.</summary>
        private static string? MessageOf(string body)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (string name in new[] { "message", "msg", "errorMessage", "description", "error" })
                    {
                        if (doc.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null)
                        {
                            return value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // Not JSON: shown as it is.
            }

            return null;
        }

        /// <summary>The first of these properties that has text.</summary>
        private static string? ReadString(string body, params string[] names)
        {
            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                return doc.RootElement.ValueKind != JsonValueKind.Object
                    ? null
                    : names.Select(n => Text(doc.RootElement, n)).FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        [GeneratedRegex(@"\{\{\s*[A-Za-z0-9_]+\s*\}\}")]
        private static partial Regex VariablePattern();

        [GeneratedRegex(@"\$\d+")]
        private static partial Regex ValuePattern();

        [GeneratedRegex(@"(?<!\d)(?:\+?91)?[6-9]\d{9}(?!\d)")]
        private static partial Regex MobilePattern();

        [GeneratedRegex(@"(/(?:f|form)/)[A-Za-z0-9_\-=]+")]
        private static partial Regex LinkCodePattern();

        [GeneratedRegex(@"\s+")]
        private static partial Regex SpacePattern();
    }
}
