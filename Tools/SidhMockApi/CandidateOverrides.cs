using System.Text.Json;
using System.Text.Json.Nodes;

namespace SidhMockApi
{
    /// <summary>
    /// Changes to individual candidates, from a small JSON file (MockSidh:OverridesFile), applied on top of the generated
    /// (or seed) records. For example, to give a test candidate your own phone, or to imitate SIDH correcting a wrong
    /// number:
    ///
    ///   [ { "referenceId": "SIDHM0000001", "phone": "98XXXXXXXX" },
    ///     { "referenceId": "SIDHM0000002", "phone": null, "status": "Placed" } ]
    ///
    /// Any field given replaces the generated one (null empties it, e.g. a candidate with no number). referenceId only
    /// names the candidate; stateId and state cannot be changed here, because the state filter is worked out at start-up
    /// (move candidates between states with MockSidh:States instead).
    ///
    /// The file is read again whenever it is saved, so a change shows on the next request without a restart. The
    /// platform keeps the candidate list for Sidh:CacheSeconds (30 s), so it sees the change within that time.
    /// </summary>
    public sealed class CandidateOverrides
    {
        private static readonly HashSet<string> Fixed = new(StringComparer.OrdinalIgnoreCase) { "referenceId", "stateId", "state" };
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly string? _file;
        private readonly ILogger _logger;
        private readonly object _lock = new();
        private DateTime _loadedStamp = DateTime.MinValue;
        private Dictionary<string, JsonObject> _byReference = new(StringComparer.OrdinalIgnoreCase);

        public CandidateOverrides(string? file, ILogger logger)
        {
            _file = string.IsNullOrWhiteSpace(file) ? null : file;
            _logger = logger;
        }

        public bool Enabled => _file is not null;

        /// <summary>The candidate with any changes from the file applied; the same object when there are none.</summary>
        public MockCandidate Apply(MockCandidate candidate)
        {
            Dictionary<string, JsonObject> current = Current();
            if (!current.TryGetValue(candidate.ReferenceId, out JsonObject? changes))
            {
                return candidate;
            }

            JsonObject record = JsonSerializer.SerializeToNode(candidate, Json)!.AsObject();
            foreach ((string name, JsonNode? value) in changes)
            {
                // Match the record's own field name whatever the case used in the file ("Phone" or "phone").
                string? field = record.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
                if (field is null || Fixed.Contains(field))
                {
                    continue;
                }

                record[field] = value?.DeepClone();
            }

            return record.Deserialize<MockCandidate>(Json) ?? candidate;
        }

        private Dictionary<string, JsonObject> Current()
        {
            if (_file is null)
            {
                return _byReference;
            }

            DateTime stamp = File.Exists(_file) ? File.GetLastWriteTimeUtc(_file) : DateTime.MinValue;
            if (stamp == _loadedStamp)
            {
                return _byReference;
            }

            lock (_lock)
            {
                if (stamp == _loadedStamp)
                {
                    return _byReference;
                }

                var map = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
                if (stamp != DateTime.MinValue)
                {
                    try
                    {
                        JsonArray? list = JsonNode.Parse(File.ReadAllText(_file), documentOptions: new JsonDocumentOptions
                        {
                            CommentHandling = JsonCommentHandling.Skip,
                            AllowTrailingCommas = true,
                        })?.AsArray();

                        foreach (JsonNode? item in list ?? new JsonArray())
                        {
                            if (item is JsonObject obj && obj.FirstOrDefault(p => string.Equals(p.Key, "referenceId", StringComparison.OrdinalIgnoreCase)).Value?.GetValue<string>() is { Length: > 0 } id)
                            {
                                if (obj.Any(p => string.Equals(p.Key, "stateId", StringComparison.OrdinalIgnoreCase) || string.Equals(p.Key, "state", StringComparison.OrdinalIgnoreCase)))
                                {
                                    _logger.LogWarning("Override for {ReferenceId}: stateId/state are ignored (use MockSidh:States to place candidates).", id);
                                }

                                map[id.Trim()] = obj;
                            }
                        }

                        _logger.LogInformation("Loaded {Count} candidate override(s) from {File}.", map.Count, _file);
                    }
                    catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException)
                    {
                        // A half-saved or mistyped file keeps the previous overrides rather than stopping the mock.
                        _logger.LogWarning("The overrides file {File} could not be read ({Error}); the previous overrides stay in use.", _file, ex.Message);
                        return _byReference;
                    }
                }

                _byReference = map;
                _loadedStamp = stamp;
                return map;
            }
        }
    }
}
