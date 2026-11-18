using System.Text.Json;

namespace SIDH_Api.Integrations.Smartflo
{
    /// <summary>One lead list as attached to a dialer campaign: its id and whether it is active (1) or not (0).</summary>
    public sealed record AttachedList(string ListId, int Status);

    /// <summary>
    /// Reads a dialer campaign as Smartflo returns it (GET /v1/dialer/campaign/{id}), for attaching a lead list without
    /// disturbing anything else. Smartflo documents neither that answer nor whether its update (a PUT) keeps the fields it
    /// is not sent, so the reading is tolerant and the caller attaches only when everything needed was found, and checks
    /// the campaign again afterwards.
    /// </summary>
    public static class SmartfloCampaignLists
    {
        /// <summary>Smartflo allows at most this many active lead lists on one dialer campaign.</summary>
        public const int MaxActiveLists = 3;

        private static readonly string[] MapNames = { "lead_list_map", "lead_lists", "leadListMap", "lead_list" };

        /// <summary>The campaign object: the root, or the object (or first array item) under "data".</summary>
        public static JsonElement? Campaign(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (JsonProperty p in root.EnumerateObject())
            {
                if (!string.Equals(p.Name, "data", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (p.Value.ValueKind == JsonValueKind.Object)
                {
                    return p.Value;
                }

                if (p.Value.ValueKind == JsonValueKind.Array && p.Value.GetArrayLength() > 0 && p.Value[0].ValueKind == JsonValueKind.Object)
                {
                    return p.Value[0];
                }
            }

            return root;
        }

        public static string? Name(JsonElement campaign) => SmartfloJson.FirstString(campaign, "name", "campaign_name");

        /// <summary>
        /// The lead lists attached to the campaign, or null when the answer has no lead-list map at all (then nothing may be
        /// changed: sending only our list could drop the others). An empty map is an empty list, not null.
        /// </summary>
        public static List<AttachedList>? Lists(JsonElement campaign)
        {
            if (campaign.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (JsonProperty p in campaign.EnumerateObject())
            {
                if (!MapNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                JsonElement value = p.Value;

                // Some APIs return the map as a JSON string.
                if (value.ValueKind == JsonValueKind.String)
                {
                    using JsonDocument? inner = SmartfloJson.TryParse(value.GetString());
                    return inner is null ? null : ReadArray(inner.RootElement);
                }

                if (value.ValueKind == JsonValueKind.Null)
                {
                    return new List<AttachedList>();
                }

                return ReadArray(value);
            }

            return null;
        }

        private static List<AttachedList>? ReadArray(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var lists = new List<AttachedList>();
            foreach (JsonElement item in value.EnumerateArray())
            {
                switch (item.ValueKind)
                {
                    case JsonValueKind.Object:
                        string? id = SmartfloJson.FirstString(item, "list_id", "lead_list_id", "id");
                        if (id is null)
                        {
                            return null;    // an entry we cannot identify: do not risk rewriting the map
                        }

                        string? status = SmartfloJson.FirstString(item, "list_status", "status");
                        if (status is null && item.TryGetProperty("list_status", out JsonElement b) && b.ValueKind is JsonValueKind.True or JsonValueKind.False)
                        {
                            status = b.ValueKind == JsonValueKind.True ? "1" : "0";
                        }

                        lists.Add(new AttachedList(id, status is "0" or "false" ? 0 : 1));
                        break;
                    case JsonValueKind.Number:
                    case JsonValueKind.String:
                        lists.Add(new AttachedList(item.ToString(), 1));
                        break;
                    default:
                        return null;
                }
            }

            return lists;
        }

        /// <summary>
        /// The campaign's settings as text, for checking nothing but the lead lists changed after an update. Timestamps and
        /// the lead-list map itself are left out.
        /// </summary>
        public static Dictionary<string, string> Settings(JsonElement campaign)
        {
            var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (campaign.ValueKind != JsonValueKind.Object)
            {
                return settings;
            }

            foreach (JsonProperty p in campaign.EnumerateObject())
            {
                string n = p.Name.ToLowerInvariant();
                bool ignored = MapNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase)
                               || n.EndsWith("_at") || n.Contains("updated") || n.Contains("modified")
                               || n is "success" or "message" or "status_message";
                if (!ignored)
                {
                    settings[p.Name] = p.Value.GetRawText();
                }
            }

            return settings;
        }

        /// <summary>The settings whose value differs (or that vanished) between two readings.</summary>
        public static List<string> Changed(Dictionary<string, string> before, Dictionary<string, string> after) =>
            before.Where(kv => !after.TryGetValue(kv.Key, out string? now) || now != kv.Value)
                  .Select(kv => kv.Key)
                  .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
                  .ToList();
    }
}
