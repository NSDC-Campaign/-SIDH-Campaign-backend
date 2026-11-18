using System.Globalization;
using System.Text.Json;
using SIDH_Api.DTOs.Webhooks;

namespace SIDH_Api.Integrations.Ozonetel
{
    /// <summary>
    /// Translates Ozonetel's asynchronous bulk-upload callback into
    /// <see cref="OzonetelUploadCallback"/>. Their payload nests the result under
    /// "data"; an unrecognised body yields null rather than throwing, so a stray
    /// callback can never break the webhook.
    /// </summary>
    public static class OzonetelWebhookParser
    {
        public static OzonetelUploadCallback? ParseUpload(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;

                // Documented shape is {"data":{…}}; tolerate a flat body too.
                JsonElement source = root.TryGetProperty("data", out JsonElement data)
                                     && data.ValueKind == JsonValueKind.Object
                    ? data
                    : root;

                string? transactionId = GetString(source, "transactionId");
                if (string.IsNullOrWhiteSpace(transactionId))
                {
                    return null;
                }

                return new OzonetelUploadCallback
                {
                    TransactionId = transactionId,
                    Status = GetString(source, "status"),
                    Message = GetString(source, "message"),
                    TotalUploaded = GetInt(source, "totalNoUploaded"),
                    NumbersProcessed = GetInt(source, "numbersProcessed"),
                    NumbersNotProcessed = GetInt(source, "numbersNotProcessed"),
                    FailedFilePath = GetString(source, "failedFilePath"),
                };
            }
            catch (JsonException)
            {
                return null;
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

        /// <summary>Their counts arrive as JSON strings ("1200"), so parse rather than cast.</summary>
        private static int? GetInt(JsonElement element, string name)
        {
            string? raw = GetString(element, name);
            return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
                ? parsed
                : null;
        }
    }
}
