using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace SIDH_Api.Integrations.Smartflo
{
    /// <summary>Keeps the one-hour login token between requests (a singleton, because the HTTP client is created per request).</summary>
    public sealed class SmartfloTokenCache
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private string? _token;
        private DateTime _expiresAtUtc = DateTime.MinValue;

        internal async Task<string> GetAsync(Func<CancellationToken, Task<(string Token, int ExpiresInSeconds)>> login, bool forceRefresh, CancellationToken cancellationToken)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (!forceRefresh && _token is not null && DateTime.UtcNow < _expiresAtUtc)
                {
                    return _token;
                }

                (string token, int seconds) = await login(cancellationToken);
                _token = token;
                // Renew a minute early, so a token never expires between being read and being used.
                _expiresAtUtc = DateTime.UtcNow.AddSeconds(Math.Max(60, seconds) - 60);
                return token;
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    public sealed record SmartfloResponse(HttpStatusCode Status, string Body)
    {
        public bool IsHttpSuccess => (int)Status is >= 200 and < 300;

        /// <summary>HTTP success and the response does not say it failed.</summary>
        public bool Succeeded
        {
            get
            {
                if (!IsHttpSuccess)
                {
                    return false;
                }

                using JsonDocument? doc = SmartfloJson.TryParse(Body);
                return doc is null || SmartfloJson.Success(doc.RootElement) != false;
            }
        }

        /// <summary>
        /// The provider's own message and, for a validation refusal (HTTP 422), the reasons it lists, or the HTTP status when it
        /// gave none. Never carries the request body. Smartflo's 422 answers are undocumented, so every text value in the answer
        /// is collected rather than one named property.
        /// </summary>
        public string Describe()
        {
            using JsonDocument? doc = SmartfloJson.TryParse(Body);
            if (doc is null)
            {
                string raw = (Body ?? string.Empty).Trim();
                return raw.Length == 0 || raw.StartsWith('<')
                    ? $"HTTP {(int)Status}"
                    : $"HTTP {(int)Status}: {SmartfloJson.Clip(SmartfloJson.MaskNumbers(raw), 300)}";
            }

            string? details = SmartfloJson.Details(doc.RootElement);
            return string.IsNullOrWhiteSpace(details) ? $"HTTP {(int)Status}" : $"HTTP {(int)Status}: {details}";
        }
    }

    /// <summary>
    /// Typed HTTP client for Smartflo's REST API: signs in (or uses a portal API token), renews the token when it
    /// expires, and waits and retries when the account's request rate is exceeded (HTTP 429).
    /// </summary>
    public class SmartfloApi
    {
        private const int MaxRateLimitRetries = 3;

        private readonly HttpClient _http;
        private readonly SmartfloSettings _settings;
        private readonly SmartfloTokenCache _tokens;
        private readonly ILogger<SmartfloApi> _logger;

        public SmartfloApi(HttpClient http, IOptions<SmartfloSettings> settings, SmartfloTokenCache tokens, ILogger<SmartfloApi> logger)
        {
            _http = http;
            _settings = settings.Value;
            _tokens = tokens;
            _logger = logger;
        }

        public bool IsConfigured => _settings.HasCredentials;

        /// <summary>Sends one request and returns the status and body. Network failures surface as exceptions.</summary>
        public async Task<SmartfloResponse> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellationToken)
        {
            bool refreshed = false;

            for (int attempt = 0; ; attempt++)
            {
                string bearer = await BearerAsync(forceRefresh: false, cancellationToken);

                using var request = new HttpRequestMessage(method, path.TrimStart('/'));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (body is not null)
                {
                    request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
                }

                using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
                string text = await response.Content.ReadAsStringAsync(cancellationToken);

                // An expired login token: sign in again once and repeat. (A portal API token cannot be renewed here.)
                if (response.StatusCode == HttpStatusCode.Unauthorized && !refreshed && string.IsNullOrWhiteSpace(_settings.ApiToken))
                {
                    refreshed = true;
                    await BearerAsync(forceRefresh: true, cancellationToken);
                    continue;
                }

                // The rate limit is shared by the whole account: wait and try again a few times before giving up.
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < MaxRateLimitRetries)
                {
                    TimeSpan wait = TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    _logger.LogWarning("Smartflo rate limit reached; waiting {Seconds}s before retrying.", wait.TotalSeconds);
                    await Task.Delay(wait, cancellationToken);
                    continue;
                }

                return new SmartfloResponse(response.StatusCode, text);
            }
        }

        private Task<string> BearerAsync(bool forceRefresh, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(_settings.ApiToken))
            {
                return Task.FromResult(_settings.ApiToken!);
            }

            return _tokens.GetAsync(LoginAsync, forceRefresh, cancellationToken);
        }

        private async Task<(string Token, int ExpiresInSeconds)> LoginAsync(CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, _settings.LoginPath.TrimStart('/'))
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { email = _settings.Email, password = _settings.Password }),
                    Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken);
            string text = await response.Content.ReadAsStringAsync(cancellationToken);

            using JsonDocument? doc = SmartfloJson.TryParse(text);
            string? token = doc is null ? null : SmartfloJson.FirstString(doc.RootElement, "access_token", "token");

            if (!response.IsSuccessStatusCode || string.IsNullOrWhiteSpace(token) || (doc is not null && SmartfloJson.Success(doc.RootElement) == false))
            {
                // The message is the provider's own ("The username or password is incorrect."); the password is never logged.
                string message = doc is null ? $"HTTP {(int)response.StatusCode}" : SmartfloJson.Message(doc.RootElement) ?? $"HTTP {(int)response.StatusCode}";
                throw new InvalidOperationException("Smartflo sign-in failed: " + message);
            }

            int seconds = int.TryParse(SmartfloJson.FirstString(doc!.RootElement, "expires_in"), out int s) ? s : 3600;
            _logger.LogInformation("Smartflo sign-in succeeded; token valid for {Seconds}s.", seconds);
            return (token!, seconds);
        }
    }
}
