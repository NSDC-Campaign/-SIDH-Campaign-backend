using System.Globalization;
using System.Text.Json;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Helpers;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Reads Tata Tele SMS webhook callbacks:
    /// {"botId":"...","event":"delivered"|"failed","messageId":"...","recipient":"+91...","timestamp":"2026-10-28T09:15:42.000Z",
    ///  "template":{"name":"...","id":"..."},"error":{"code":"403","description":"..."}}.
    /// One callback per message is documented; an array of them is accepted too. Unknown events and entries without a
    /// message id are skipped. The recipient number is never read.
    /// </summary>
    public static class TataSmsWebhookParser
    {
        public static IReadOnlyList<DeliveryReportUpdate> Parse(string? body)
        {
            var updates = new List<DeliveryReportUpdate>();
            if (string.IsNullOrWhiteSpace(body))
            {
                return updates;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in root.EnumerateArray())
                    {
                        Add(item, updates);
                    }
                }
                else
                {
                    Add(root, updates);
                }
            }
            catch (JsonException)
            {
                // Not JSON: nothing to apply.
            }

            return updates;
        }

        private static void Add(JsonElement item, List<DeliveryReportUpdate> updates)
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            string? messageId = Str(item, "messageId");
            string? evt = Str(item, "event");
            if (string.IsNullOrWhiteSpace(messageId) || string.IsNullOrWhiteSpace(evt))
            {
                return;
            }

            DateTime? at = DateTime.TryParse(Str(item, "timestamp"), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime parsed)
                ? parsed
                : null;

            if (string.Equals(evt, "delivered", StringComparison.OrdinalIgnoreCase))
            {
                updates.Add(new DeliveryReportUpdate
                {
                    ProviderMessageId = messageId.Trim(),
                    Status = SmsStatus.Delivered,
                    DeliveredDate = at ?? DateTime.UtcNow,
                });
            }
            else if (string.Equals(evt, "failed", StringComparison.OrdinalIgnoreCase))
            {
                string? code = null, description = null;
                if (item.TryGetProperty("error", out JsonElement error) && error.ValueKind == JsonValueKind.Object)
                {
                    code = Str(error, "code");
                    description = Str(error, "description");
                }

                string text = string.IsNullOrWhiteSpace(description) ? "Not delivered" : description.Trim();
                string message = $"Tata Tele: {text}{(string.IsNullOrWhiteSpace(code) ? string.Empty : $" (code {code})")}";
                updates.Add(new DeliveryReportUpdate
                {
                    ProviderMessageId = messageId.Trim(),
                    Status = SmsStatus.Failed,
                    ErrorMessage = message.Length > 1000 ? message[..1000] : message,
                });
            }
        }

        private static string? Str(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value)
                ? value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.Number => value.GetRawText(),
                    _ => null,
                }
                : null;
    }
}
