// A stand-in for the SIDH candidate API, with offset/limit paging and a stateId filter like the real one. For
// development and performance tests only. See README.md.
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SidhMockApi;

var builder = WebApplication.CreateBuilder(args);
var settings = builder.Configuration.GetSection("MockSidh").Get<MockSettings>() ?? new MockSettings();
var app = builder.Build();

// Fixed records served before the generated ones (for example a team's own test candidates).
List<MockCandidate> seeds = new();
if (!string.IsNullOrWhiteSpace(settings.SeedFile))
{
    string file = Path.IsPathRooted(settings.SeedFile) ? settings.SeedFile : Path.Combine(app.Environment.ContentRootPath, settings.SeedFile);
    seeds = JsonSerializer.Deserialize<List<MockCandidate>>(File.ReadAllText(file), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new();
    app.Logger.LogInformation("Loaded {Count} fixed record(s) from {File}.", seeds.Count, file);
}

// Changes to single candidates (for example their phone), re-read whenever the file is saved.
string? overridesPath = string.IsNullOrWhiteSpace(settings.OverridesFile)
    ? null
    : Path.IsPathRooted(settings.OverridesFile) ? settings.OverridesFile : Path.Combine(app.Environment.ContentRootPath, settings.OverridesFile);
var overrides = new CandidateOverrides(overridesPath, app.Logger);

// MockSidh:States, when set, says exactly how many candidates each state gets (and Count is ignored). They are laid
// out state by state in state-ID order: with { "8": 120000, "20": 140000 }, SIDHM0000001-SIDHM0120000 are Haryana and
// SIDHM0120001-SIDHM0260000 are Punjab, on every run.
var ranges = new List<(int StateId, int From, int To)>();
foreach (var entry in (settings.States ?? new Dictionary<string, int>())
             .Select(e => (Ok: int.TryParse(e.Key, NumberStyles.None, CultureInfo.InvariantCulture, out int id), Id: id, Count: e.Value))
             .OrderBy(e => e.Id))
{
    if (!entry.Ok || !CandidateGenerator.IsKnownState(entry.Id) || entry.Count < 0)
    {
        throw new InvalidOperationException($"MockSidh:States has an entry that is not a known state ID with a count of 0 or more (state {entry.Id}).");
    }

    int from = ranges.Count == 0 ? 0 : ranges[^1].To;
    ranges.Add((entry.Id, from, from + entry.Count));
}

int generated = ranges.Count > 0 ? ranges[^1].To : Math.Max(0, settings.Count);
int total = seeds.Count + generated;

// The state of generated candidate g: from its range when States is set, otherwise spread by population.
int? FixedState(int g)
{
    foreach (var range in ranges)
    {
        if (g < range.To)
        {
            return range.StateId;
        }
    }

    return null;
}

MockCandidate Make(int i) => overrides.Apply(i < seeds.Count
    ? seeds[i]
    : CandidateGenerator.Create(i - seeds.Count, settings.Seed, FixedState(i - seeds.Count)));

// Which positions belong to which state, worked out once at start-up (a fraction of a second for 1.2 lakh), so a
// state filter pages through only that state's candidates. Positions stay in order, so paging is stable.
var timer0 = Stopwatch.StartNew();
var byState = new Dictionary<int, List<int>>();
for (int i = 0; i < total; i++)
{
    int? state = i < seeds.Count
        ? seeds[i].StateId
        : FixedState(i - seeds.Count) ?? CandidateGenerator.StateIdOf(i - seeds.Count, settings.Seed);
    if (state is int id)
    {
        if (!byState.TryGetValue(id, out List<int>? list))
        {
            byState[id] = list = new List<int>();
        }

        list.Add(i);
    }
}

app.Logger.LogInformation("Mock SIDH: {Total} candidate(s) in {States} state(s) at {Path}, envelope {Envelope}, max page {MaxLimit} (indexed in {Ms} ms).",
    total, byState.Count, settings.Path, settings.Envelope, settings.MaxLimit, timer0.ElapsedMilliseconds);

app.MapGet("/", () => Results.Json(new
{
    service = "Mock SIDH candidate API (synthetic data, for testing only)",
    candidates = total,
    path = settings.Path,
    paging = "?offset=0&limit=500",
    stateFilter = "?stateId=8 or ?stateId=8,14 (or stateId repeated)",
    envelope = settings.Envelope,
    maxLimit = settings.MaxLimit,
    candidatesByState = byState.OrderBy(s => s.Key).ToDictionary(s => s.Key.ToString(CultureInfo.InvariantCulture), s => s.Value.Count),
}));

app.MapGet(settings.Path, async (HttpRequest request, ILogger<MockSettings> log, CancellationToken cancellationToken) =>
{
    if (!string.IsNullOrEmpty(settings.ApiKey))
    {
        string presented = request.Headers[settings.ApiKeyHeader].ToString();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(presented), Encoding.UTF8.GetBytes(settings.ApiKey)))
        {
            return Results.Json(new { error = "Missing or wrong API key." }, statusCode: StatusCodes.Status401Unauthorized);
        }
    }

    bool paged = request.Query.ContainsKey("offset") || request.Query.ContainsKey("limit");
    if (!TryRead(request.Query["offset"], 0, 0, out int offset) || !TryRead(request.Query["limit"], settings.MaxLimit, 1, out int limit))
    {
        return Results.Json(new { error = "offset and limit must be whole numbers, offset 0 or more and limit 1 or more." }, statusCode: 400);
    }

    // stateId=8, stateId=8,14 or stateId=8&stateId=14. Absent = every state.
    List<int>? states = null;
    if (request.Query.TryGetValue("stateId", out var rawStates))
    {
        states = new List<int>();
        foreach (string part in rawStates.SelectMany(v => (v ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out int id) || id < 1)
            {
                return Results.Json(new { error = "stateId must be one or more whole numbers, for example stateId=8 or stateId=8,14." }, statusCode: 400);
            }

            states.Add(id);
        }
    }

    // The positions this request can see: all of them, or only the chosen states' (in their original order).
    IReadOnlyList<int>? positions = states is null
        ? null
        : states.Distinct().SelectMany(s => byState.TryGetValue(s, out List<int>? list) ? list : Enumerable.Empty<int>()).Order().ToList();
    int matching = positions?.Count ?? total;

    if (!paged)
    {
        offset = 0;
        limit = settings.AllWithoutPaging ? Math.Max(1, matching) : settings.MaxLimit;
    }
    else
    {
        // Like a real API: a page larger than the maximum is cut down, not refused.
        limit = Math.Min(limit, Math.Max(1, settings.MaxLimit));
    }

    if (settings.DelayMs > 0)
    {
        await Task.Delay(settings.DelayMs, cancellationToken);
    }

    var timer = Stopwatch.StartNew();
    int end = (int)Math.Min((long)offset + limit, matching);
    var items = new List<MockCandidate>(Math.Max(0, end - offset));
    for (int k = offset; k < end; k++)
    {
        int i = positions is null ? k : positions[k];
        items.Add(Make(i));
    }

    log.LogInformation("offset {Offset}, limit {Limit}, states {States}: {Count} of {Matching} candidate(s) in {Ms} ms.",
        offset, limit, states is null ? "all" : string.Join(",", states), items.Count, matching, timer.ElapsedMilliseconds);

    return settings.Envelope
        ? Results.Json(new { total = matching, count = items.Count, offset, limit, data = items })
        : Results.Json(items);
});

app.Run();

static bool TryRead(string? value, int fallback, int min, out int result)
{
    if (string.IsNullOrWhiteSpace(value))
    {
        result = fallback;
        return true;
    }

    return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result >= min;
}

namespace SidhMockApi
{
    public sealed class MockSettings
    {
        public int Count { get; set; } = 11;
        public int Seed { get; set; } = 20261118;
        public string Path { get; set; } = "/api/sidhcandidates";
        public bool Envelope { get; set; } = true;
        public int MaxLimit { get; set; } = 5000;
        public bool AllWithoutPaging { get; set; } = true;
        public int DelayMs { get; set; }
        public string? ApiKey { get; set; }
        public string ApiKeyHeader { get; set; } = "X-Api-Key";
        public string? SeedFile { get; set; }

        /// <summary>State ID -> how many candidates in it. When set, Count is ignored.</summary>
        public Dictionary<string, int>? States { get; set; }

        /// <summary>JSON list of changes to single candidates (see CandidateOverrides). Re-read when saved.</summary>
        public string? OverridesFile { get; set; }
    }
}
