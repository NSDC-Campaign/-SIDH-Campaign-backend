using System.Text.Json;
using System.Text.Json.Nodes;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// How many files an SMS send takes, kept inside the run's own JSON (CampaignRun.RequestJson) next to the operator's
    /// choices, so it needs no column of its own. Reading the choices ignores it.
    /// </summary>
    public static class PlannedSmsFiles
    {
        private const string Name = "plannedFiles";

        public static string Write(string requestJson, int files)
        {
            JsonObject json = JsonNode.Parse(requestJson) as JsonObject ?? new JsonObject();
            json[Name] = files;
            return json.ToJsonString();
        }

        /// <summary>Null for a run whose people have not been grouped yet, or one from before this was kept.</summary>
        public static int? Read(string? requestJson)
        {
            if (string.IsNullOrWhiteSpace(requestJson))
            {
                return null;
            }

            try
            {
                return JsonNode.Parse(requestJson) is JsonObject json && json[Name] is JsonValue value && value.TryGetValue(out int files) ? files : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
