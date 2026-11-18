using System.Globalization;
using System.Net.Http.Json;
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
    /// </summary>
    public class SidhCandidateService : ISidhCandidateService
    {
        private const string CacheKey = "sidh:candidates";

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

            string path = string.IsNullOrWhiteSpace(_settings.UsersPath) ? "users" : _settings.UsersPath.TrimStart('/');
            Uri effectiveUrl = new Uri(_http.BaseAddress!, path);

            List<SidhCandidatePayload>? payload;
            try
            {
                payload = await _http.GetFromJsonAsync<List<SidhCandidatePayload>>(path, cancellationToken);
            }
            catch (Exception ex)
            {
                // Logged with the fully resolved URL so a stale/misconfigured BaseUrl
                // (e.g. an app process still running with a config snapshot from before
                // an appsettings.json edit — appsettings binds once at startup) is
                // immediately visible instead of a bare, unattributed failure.
                _logger.LogError(ex, "SIDH candidate fetch failed calling {Url}.", effectiveUrl);
                throw;
            }

            IReadOnlyList<SidhCandidate> candidates = (payload ?? new List<SidhCandidatePayload>())
                .Where(p => !string.IsNullOrWhiteSpace(p.ReferenceId))
                .Select(p => Map(p, _logger))
                .ToList();

            if (_settings.CacheSeconds > 0)
            {
                _cache.Set(CacheKey, candidates, TimeSpan.FromSeconds(_settings.CacheSeconds));
            }

            _logger.LogInformation("Fetched {Count} candidate(s) from SIDH ({Url}).", candidates.Count, effectiveUrl);
            return candidates;
        }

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
