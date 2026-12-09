using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// Reads candidates from the SIDH REST API via a typed HttpClient (registered
    /// with HttpClientFactory). The list endpoint and base URL come from
    /// configuration, so the mock can be swapped for the real SIDH API by changing
    /// only appsettings. The list is briefly cached so a campaign send does not
    /// re-fetch it once per recipient. Contact details are never persisted.
    ///
    /// The list is read in pages (offset and limit, see <see cref="SidhSettings"/>), and the rest of the application
    /// still sees one complete list. The fetch is all-or-nothing: a page that fails after its retry fails the whole
    /// read, because a partial list would make a campaign silently miss candidates.
    /// </summary>
    public class SidhCandidateService : ISidhCandidateService
    {
        private const string CacheKey = "sidh:candidates";

        private static readonly string[] ItemNames = { "data", "items", "results", "records", "candidates", "users" };
        private static readonly string[] TotalNames = { "total", "totalCount", "total_count", "totalRecords", "totalItems" };
        private static readonly string[] TotalContainers = { "meta", "pagination", "paging", "page" };
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        // One fetch at a time per process: when the cache runs out, the requests that arrive together wait for the one
        // fetch instead of each reading the whole list from SIDH.
        private static readonly SemaphoreSlim FetchLock = new(1, 1);

        // One read per set of states at a time (reads of different states do not wait for each other).
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> StateLocks = new();

        private readonly HttpClient _http;
        private readonly IMemoryCache _cache;
        private readonly SidhSettings _settings;
        private readonly ILogger<SidhCandidateService> _logger;

        public SidhCandidateService(
            HttpClient http,
            IMemoryCache cache,
            IOptions<SidhSettings> settings,
            ILogger<SidhCandidateService> logger)
        {
            _http = http;
            _cache = cache;
            _settings = settings.Value;
            _logger = logger;
        }

        public async Task<IReadOnlyList<SidhCandidate>> GetCandidatesAsync(CancellationToken cancellationToken = default)
        {
            if (_cache.TryGetValue(CacheKey, out IReadOnlyList<SidhCandidate>? cached) && cached is not null)
            {
                return cached;
            }

            await FetchLock.WaitAsync(cancellationToken);
            try
            {
                // Another request (or the background refresh) may have filled the cache while this one waited.
                if (_cache.TryGetValue(CacheKey, out cached) && cached is not null)
                {
                    return cached;
                }

                return Remember(CacheKey, await ReadAsync(null, cancellationToken));
            }
            finally
            {
                FetchLock.Release();
            }
        }

        public async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            // Read a fresh copy while requests keep using the current one (they only wait when there is none), then
            // swap it in. So after start-up nobody waits for the full read again.
            await FetchLock.WaitAsync(cancellationToken);
            try
            {
                Remember(CacheKey, await ReadAsync(null, cancellationToken));
            }
            finally
            {
                FetchLock.Release();
            }
        }

        public async Task<IReadOnlyList<SidhCandidate>> GetCandidatesInStatesAsync(
            IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default)
        {
            int[] states = (stateIds ?? Array.Empty<int>()).Where(s => s > 0).Distinct().Order().ToArray();
            if (states.Length == 0 || _settings.PageSize <= 0 || string.IsNullOrWhiteSpace(_settings.StateParameter))
            {
                return await GetCandidatesAsync(cancellationToken);
            }

            // The whole list already held (the background refresh keeps it): pick the states from it, no request at all.
            // Candidates SIDH gives no state ID for are passed on, for the caller to place by state name.
            if (_cache.TryGetValue(CacheKey, out IReadOnlyList<SidhCandidate>? whole) && whole is not null)
            {
                return whole.Where(c => c.StateId is null || states.Contains(c.StateId.Value)).ToList();
            }

            string key = "sidh:candidates:states:" + string.Join(",", states);
            if (_cache.TryGetValue(key, out IReadOnlyList<SidhCandidate>? part) && part is not null)
            {
                return part;
            }

            SemaphoreSlim gate = StateLocks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(cancellationToken);
            try
            {
                if (_cache.TryGetValue(key, out part) && part is not null)
                {
                    return part;
                }

                string filter = Uri.EscapeDataString(_settings.StateParameter!) + "="
                    + string.Join(",", states.Select(s => s.ToString(CultureInfo.InvariantCulture)));
                IReadOnlyList<SidhCandidate> read = await ReadAsync(filter, cancellationToken);

                // An API that ignores the filter sends other states too: then this read is not what it claims, and the
                // whole list is used instead.
                if (read.Any(c => c.StateId is int s && !states.Contains(s)))
                {
                    _logger.LogWarning("SIDH ignored the '{Parameter}' filter; reading the whole list instead.", _settings.StateParameter);
                    return await GetCandidatesAsync(cancellationToken);
                }

                return Remember(key, read);
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>Reads the list (or the part a filter selects) from SIDH and maps it. Logs how long it took.</summary>
        private async Task<IReadOnlyList<SidhCandidate>> ReadAsync(string? filter, CancellationToken cancellationToken)
        {
            string path = string.IsNullOrWhiteSpace(_settings.UsersPath) ? "users" : _settings.UsersPath.TrimStart('/');
            Uri effectiveUrl = new Uri(_http.BaseAddress!, path);

            var timer = Stopwatch.StartNew();
            (List<SidhCandidatePayload> payload, int pages) result;
            try
            {
                result = await FetchAllAsync(path, cancellationToken, filter);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Logged with the fully resolved URL so a stale/misconfigured BaseUrl
                // (e.g. an app process still running with a config snapshot from before
                // an appsettings.json edit — appsettings binds once at startup) is
                // immediately visible instead of a bare, unattributed failure.
                _logger.LogError(ex, "SIDH candidate fetch failed calling {Url}.", effectiveUrl);
                throw;
            }

            IReadOnlyList<SidhCandidate> candidates = result.payload
                .Select(p => Map(p, _logger))
                .ToList();

            _logger.LogInformation("Fetched {Count} candidate(s) from SIDH in {Pages} request(s), {Ms} ms ({Url}{Filter}).",
                candidates.Count, result.pages, timer.ElapsedMilliseconds, effectiveUrl, filter is null ? string.Empty : " " + filter);
            return candidates;
        }

        private IReadOnlyList<SidhCandidate> Remember(string key, IReadOnlyList<SidhCandidate> value)
        {
            if (_settings.EffectiveCacheSeconds > 0)
            {
                _cache.Set(key, value, TimeSpan.FromSeconds(_settings.EffectiveCacheSeconds));
            }

            return value;
        }

        public async Task<int> CountAsync(IReadOnlyCollection<int>? stateIds, CancellationToken cancellationToken = default)
        {
            int[] states = (stateIds ?? Array.Empty<int>()).Where(s => s > 0).Distinct().Order().ToArray();
            string countKey = "sidh:count:" + string.Join(",", states);

            if (_cache.TryGetValue(countKey, out int cachedCount))
            {
                return cachedCount;
            }

            // Already holding the whole list: counting it costs nothing.
            if (_cache.TryGetValue(CacheKey, out IReadOnlyList<SidhCandidate>? list) && list is not null)
            {
                return Remember(countKey, CountIn(list, states));
            }

            // Ask SIDH for one record and read its total: one small request instead of the whole list.
            if (_settings.PageSize > 0 && !string.IsNullOrWhiteSpace(_settings.StateParameter))
            {
                string path = string.IsNullOrWhiteSpace(_settings.UsersPath) ? "users" : _settings.UsersPath.TrimStart('/');
                string? filter = states.Length == 0
                    ? null
                    : Uri.EscapeDataString(_settings.StateParameter) + "=" + string.Join(",", states.Select(s => s.ToString(CultureInfo.InvariantCulture)));

                try
                {
                    Page probe = await FetchPageAsync(path, 0, 1, cancellationToken, filter);

                    // Trusted only when the API reports a total and, if a record came back, it is in a requested state:
                    // an API that ignores the filter would otherwise give the count of everyone.
                    bool filterHonoured = states.Length == 0
                        || probe.Items.Count == 0
                        || probe.Items.All(p => p.StateId is int s && states.Contains(s));
                    if (probe.Total is int total && probe.Items.Count <= 1 && filterHonoured)
                    {
                        return Remember(countKey, total);
                    }

                    _logger.LogInformation("SIDH gave no usable total for a count by state; counting the full list instead.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "Counting candidates through SIDH's total failed; counting the full list instead.");
                }
            }

            return Remember(countKey, CountIn(await GetCandidatesAsync(cancellationToken), states));
        }

        private int Remember(string key, int count)
        {
            if (_settings.EffectiveCacheSeconds > 0)
            {
                _cache.Set(key, count, TimeSpan.FromSeconds(_settings.EffectiveCacheSeconds));
            }

            return count;
        }

        private static int CountIn(IReadOnlyList<SidhCandidate> list, int[] states) =>
            states.Length == 0 ? list.Count : list.Count(c => c.StateId is int s && states.Contains(s));

        // ------------------------------------------------------------------ paging

        /// <summary>One page as the API returned it: the records, and the total when the API reports one.</summary>
        private sealed record Page(List<SidhCandidatePayload> Items, int? Total);

        private async Task<(List<SidhCandidatePayload> Items, int Pages)> FetchAllAsync(string path, CancellationToken cancellationToken, string? extraQuery = null)
        {
            var all = new List<SidhCandidatePayload>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Records without a reference ID cannot be used; a record seen before (offset paging over data that changes
            // can return one twice) is kept once.
            int AddNew(IEnumerable<SidhCandidatePayload> items)
            {
                int added = 0;
                foreach (SidhCandidatePayload p in items)
                {
                    if (!string.IsNullOrWhiteSpace(p.ReferenceId) && seen.Add(p.ReferenceId.Trim()))
                    {
                        all.Add(p);
                        added++;
                    }
                }

                return added;
            }

            int limit = _settings.PageSize;
            if (limit <= 0)
            {
                Page whole = await FetchPageAsync(path, null, null, cancellationToken, extraQuery);
                AddNew(whole.Items);
                return (all, 1);
            }

            Page first = await FetchPageAsync(path, 0, limit, cancellationToken, extraQuery);
            AddNew(first.Items);
            int pages = 1;

            // The API ignored the limit and sent everything: that is the whole list.
            if (first.Items.Count > limit || first.Items.Count == 0)
            {
                return (all, pages);
            }

            if (first.Total is int total && total >= first.Items.Count)
            {
                // The total is known, so the remaining pages can be fetched side by side. If the API sent fewer than
                // asked for, it caps its pages; step by what it actually sends, or records would be skipped.
                int step = first.Items.Count < limit && first.Items.Count < total ? first.Items.Count : limit;
                var offsets = new List<int>();
                for (int offset = step; offset < total; offset += step)
                {
                    offsets.Add(offset);
                }

                if (offsets.Count + 1 > _settings.MaxPages)
                {
                    throw new InvalidOperationException(
                        $"SIDH reports {total} candidate(s), which needs {offsets.Count + 1} page(s) of {step}: more than Sidh:MaxPages ({_settings.MaxPages}).");
                }

                using var gate = new SemaphoreSlim(Math.Max(1, _settings.MaxParallelRequests));
                Task<Page>[] tasks = offsets.Select(async offset =>
                {
                    await gate.WaitAsync(cancellationToken);
                    try
                    {
                        return await FetchPageAsync(path, offset, step, cancellationToken, extraQuery);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }).ToArray();

                Page[] rest = await Task.WhenAll(tasks);
                foreach (Page page in rest)
                {
                    AddNew(page.Items);
                }

                pages += rest.Length;
                if (all.Count < total)
                {
                    _logger.LogWarning("SIDH reported {Total} candidate(s) but {Count} distinct ones were received (the list may have changed while it was read).",
                        total, all.Count);
                }

                return (all, pages);
            }

            // No total: keep reading until a page comes back empty. A short page is not taken as the end, because an API
            // that caps its page size returns short pages all the way through.
            int next = first.Items.Count;
            while (true)
            {
                if (pages >= _settings.MaxPages)
                {
                    throw new InvalidOperationException(
                        $"SIDH was still returning candidates after {pages} page(s): more than Sidh:MaxPages ({_settings.MaxPages}).");
                }

                Page page = await FetchPageAsync(path, next, limit, cancellationToken, extraQuery);
                pages++;
                if (page.Items.Count == 0)
                {
                    break;
                }

                if (AddNew(page.Items) == 0)
                {
                    // Nothing new: the API returns the same records whatever the offset (a mock without paging).
                    if (first.Items.Count >= limit)
                    {
                        _logger.LogWarning("SIDH returned only records already received at offset {Offset}; it seems to ignore '{Offset}'. The list is taken as complete.",
                            next, _settings.OffsetParameter);
                    }

                    break;
                }

                next += page.Items.Count;
            }

            return (all, pages);
        }

        private async Task<Page> FetchPageAsync(string path, int? offset, int? limit, CancellationToken cancellationToken, string? extraQuery = null)
        {
            string url = path;
            if (offset is not null && limit is not null)
            {
                url += (path.Contains('?') ? "&" : "?")
                    + Uri.EscapeDataString(_settings.OffsetParameter) + "=" + offset.Value.ToString(CultureInfo.InvariantCulture)
                    + "&" + Uri.EscapeDataString(_settings.LimitParameter) + "=" + limit.Value.ToString(CultureInfo.InvariantCulture);
            }

            if (!string.IsNullOrEmpty(extraQuery))
            {
                url += (url.Contains('?') ? "&" : "?") + extraQuery;
            }

            // One retry for what is usually passing: a timeout, a dropped connection, 429 or a 5xx.
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    using HttpResponseMessage response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                    if (attempt == 1 && IsTransient(response.StatusCode))
                    {
                        await Task.Delay(RetryDelay(response), cancellationToken);
                        continue;
                    }

                    // A refused key is the commonest set-up mistake; say which side it is on (never the key itself).
                    if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        throw new HttpRequestException(
                            string.IsNullOrWhiteSpace(_settings.ApiKey)
                                ? $"SIDH refused the request ({(int)response.StatusCode}): no API key is configured here. Set Sidh:ApiKey (dotnet user-secrets on a developer machine, Sidh__ApiKey on Azure) and restart the API."
                                : $"SIDH refused the request ({(int)response.StatusCode}): the configured key, sent in header '{_settings.ApiKeyHeader}', was not accepted. Check it matches the key set on the SIDH API (MockSidh__ApiKey for the mock).",
                            null,
                            response.StatusCode);
                    }

                    response.EnsureSuccessStatusCode();
                    await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
                    using JsonDocument doc = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken);
                    return Read(doc.RootElement);
                }
                catch (Exception ex) when (attempt == 1 && !cancellationToken.IsCancellationRequested
                                           && ex is HttpRequestException { StatusCode: null } or TaskCanceledException)
                {
                    _logger.LogWarning("SIDH request at offset {Offset} failed ({Error}); retrying once.", offset, ex.GetType().Name);
                    await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
                }
            }
        }

        private static bool IsTransient(HttpStatusCode status) =>
            status == HttpStatusCode.TooManyRequests || (int)status >= 500;

        private static TimeSpan RetryDelay(HttpResponseMessage response)
        {
            TimeSpan? asked = response.Headers.RetryAfter?.Delta
                ?? (response.Headers.RetryAfter?.Date is DateTimeOffset at ? at - DateTimeOffset.UtcNow : null);
            return asked is { } d && d > TimeSpan.Zero ? (d > TimeSpan.FromSeconds(10) ? TimeSpan.FromSeconds(10) : d) : TimeSpan.FromSeconds(1);
        }

        /// <summary>A plain list of records, or a wrapper such as { "data": [...], "total": 120000 }.</summary>
        private Page Read(JsonElement root)
        {
            JsonElement? items = root.ValueKind == JsonValueKind.Array ? root : FindItems(root);
            if (items is not { } list)
            {
                throw new InvalidOperationException(
                    "The SIDH response is neither a list of candidates nor an object holding one" +
                    (string.IsNullOrWhiteSpace(_settings.ItemsProperty) ? " (set Sidh:ItemsProperty)." : $" under '{_settings.ItemsProperty}'."));
            }

            var records = new List<SidhCandidatePayload>(list.GetArrayLength());
            foreach (JsonElement item in list.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object && item.Deserialize<SidhCandidatePayload>(Json) is { } p)
                {
                    records.Add(p);
                }
            }

            return new Page(records, root.ValueKind == JsonValueKind.Object ? FindTotal(root) : null);
        }

        private JsonElement? FindItems(JsonElement obj)
        {
            if (!string.IsNullOrWhiteSpace(_settings.ItemsProperty))
            {
                return Property(obj, _settings.ItemsProperty) is { ValueKind: JsonValueKind.Array } named ? named : null;
            }

            foreach (string name in ItemNames)
            {
                if (Property(obj, name) is { } value)
                {
                    if (value.ValueKind == JsonValueKind.Array)
                    {
                        return value;
                    }

                    // { "data": { "items": [...] } }
                    if (value.ValueKind == JsonValueKind.Object && FindItems(value) is { } inner)
                    {
                        return inner;
                    }
                }
            }

            return null;
        }

        private int? FindTotal(JsonElement obj)
        {
            if (!string.IsNullOrWhiteSpace(_settings.TotalProperty))
            {
                return Number(Property(obj, _settings.TotalProperty));
            }

            foreach (string name in TotalNames)
            {
                if (Number(Property(obj, name)) is int n)
                {
                    return n;
                }
            }

            foreach (string container in TotalContainers.Concat(new[] { "data" }))
            {
                if (Property(obj, container) is { ValueKind: JsonValueKind.Object } inner)
                {
                    foreach (string name in TotalNames)
                    {
                        if (Number(Property(inner, name)) is int n)
                        {
                            return n;
                        }
                    }
                }
            }

            return null;
        }

        private static JsonElement? Property(JsonElement obj, string name)
        {
            if (obj.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (JsonProperty p in obj.EnumerateObject())
            {
                if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    return p.Value;
                }
            }

            return null;
        }

        private static int? Number(JsonElement? value) => value switch
        {
            { ValueKind: JsonValueKind.Number } v when v.TryGetInt32(out int n) && n >= 0 => n,
            { ValueKind: JsonValueKind.String } v when int.TryParse(v.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out int n) => n,
            _ => null,
        };

        public async Task<SidhCandidate?> GetCandidateByReferenceIdAsync(
            string referenceId, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(referenceId))
            {
                return null;
            }

            IReadOnlyList<SidhCandidate> all = await GetCandidatesAsync(cancellationToken);
            return all.FirstOrDefault(c => string.Equals(c.ReferenceId, referenceId, StringComparison.OrdinalIgnoreCase));
        }

        private static SidhCandidate Map(SidhCandidatePayload p, ILogger logger) => new()
        {
            ReferenceId = p.ReferenceId!,
            MobileNumber = p.Phone ?? p.MobileNumber,
            FullName = p.Name ?? p.FullName,
            Gender = p.Gender,
            State = p.State,
            StateId = p.StateId,
            Email = p.Email,
            District = p.District,
            DistrictId = p.DistrictId,
            Course = p.Course ?? p.Trade,
            CourseId = p.CourseId,
            CertificationDate = ParseDate(p.CertificationDate, p.ReferenceId, logger),
            TrainingPartner = p.TrainingPartner,
            TrainingPartnerId = p.TrainingPartnerId,
            TrainingCentre = p.TrainingCentre ?? p.TrainingCenter,
            TrainingCentreId = p.TrainingCentreId ?? p.TrainingCenterId,
            LanguagePreference = p.LanguagePreference,
            RegistrationNumber = p.RegistrationNumber,
            Status = p.Status,
        };

        /// <summary>
        /// Reads a certification date leniently. It arrives as a string rather than a
        /// DateOnly so that one badly-formed value cannot fail deserialization of the
        /// WHOLE candidate list — the fetch is all-or-nothing, and a campaign must not
        /// be blocked by a stray date on an unrelated record. Accepts a plain date
        /// ("2025-11-14") or a full timestamp, both read as invariant.
        ///
        /// An unparseable value is logged rather than silently dropped: SIDH sending
        /// day-first dates ("14/11/2025") would otherwise null out EVERY certification
        /// date with no indication that anything was wrong. Day-first is deliberately
        /// NOT accepted — "05/06/2026" is ambiguous, and guessing it would corrupt
        /// touchpoint scheduling far more quietly than refusing it does.
        /// </summary>
        private static DateOnly? ParseDate(string? value, string? referenceId, ILogger logger)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return null;
            }

            if (DateOnly.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date))
            {
                return date;
            }

            if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime timestamp))
            {
                return DateOnly.FromDateTime(timestamp);
            }

            logger.LogWarning(
                "SIDH candidate {ReferenceId} has an unrecognised certification date {Value}; treated as absent. "
                + "Expected ISO 8601 (yyyy-MM-dd).",
                referenceId, value);

            return null;
        }

        /// <summary>
        /// Tolerant of a few common SIDH field spellings (mock uses name/phone).
        /// Unknown keys in the response are silently dropped by the deserializer, so
        /// anything SIDH starts sending must be declared here before the application
        /// can see it.
        /// </summary>
        private sealed class SidhCandidatePayload
        {
            public string? ReferenceId { get; set; }
            public string? Name { get; set; }
            public string? FullName { get; set; }
            public string? Phone { get; set; }
            public string? MobileNumber { get; set; }
            public string? Gender { get; set; }
            public string? State { get; set; }
            public int? StateId { get; set; }
            public string? Email { get; set; }

            // Candidate data set of agreement clause 7.2. All optional — SIDH may not
            // carry them yet, and a missing field must degrade rather than fail.
            public string? District { get; set; }
            public int? DistrictId { get; set; }
            public string? Course { get; set; }

            /// <summary>Alternate spelling: clause 7.2 names the field "Course / job role / trade".</summary>
            public string? Trade { get; set; }
            public int? CourseId { get; set; }

            /// <summary>Kept as a string and parsed by <see cref="ParseDate"/> — see the note there.</summary>
            public string? CertificationDate { get; set; }
            public string? TrainingPartner { get; set; }
            public int? TrainingPartnerId { get; set; }
            public string? TrainingCentre { get; set; }
            public int? TrainingCentreId { get; set; }

            /// <summary>Alternate spelling: SIDH may use the American "center".</summary>
            public string? TrainingCenter { get; set; }
            public int? TrainingCenterId { get; set; }

            public string? LanguagePreference { get; set; }
            public string? RegistrationNumber { get; set; }
            public string? Status { get; set; }
        }
    }
}
