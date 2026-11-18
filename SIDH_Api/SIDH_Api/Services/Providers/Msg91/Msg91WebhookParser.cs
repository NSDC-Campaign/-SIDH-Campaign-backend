using System.Globalization;
using System.Text.Json;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Helpers;

namespace SIDH_Api.Services.Providers.Msg91
{
    /// <summary>
    /// Translates MSG91 delivery-report (DLR) webhook payloads into the neutral
    /// <see cref="DeliveryReportUpdate"/> model. MSG91 posts reports in a few
    /// shapes (a top-level array, or an array under "data"/"reports"/"statuses"),
    /// so the parser probes several field names and degrades gracefully — an
    /// unrecognised payload yields an empty list rather than throwing.
    /// </summary>
    public static class Msg91WebhookParser
    {
        /// <summary>Parses an SMS DLR payload, mapping MSG91 statuses to <see cref="SmsStatus"/>.</summary>
        public static IReadOnlyList<DeliveryReportUpdate> ParseSms(string body)
        {
            var updates = new List<DeliveryReportUpdate>();
            foreach (JsonElement item in EnumerateReports(body))
            {
                string? messageId = GetString(item, "requestId", "request_id", "requestID", "id", "message_id");
                if (string.IsNullOrWhiteSpace(messageId))
                {
                    continue;
                }

                string? raw = GetString(item, "status", "description", "statusCode", "delivery_status");
                string? canonical = MapSmsStatus(raw);
                if (canonical is null)
                {
                    continue; // unknown / non-terminal — leave the log in flight
                }

                updates.Add(new DeliveryReportUpdate
                {
                    ProviderMessageId = messageId!,
                    Status = canonical,
                    DeliveredDate = SmsStatus.IsDelivered(canonical)
                        ? GetDate(item, "deliveryTime", "delivery_time", "date", "timestamp") ?? DateTime.UtcNow
                        : null,
                    ErrorMessage = SmsStatus.IsFailed(canonical)
                        ? GetString(item, "description", "error", "reason")
                        : null,
                });
            }

            return updates;
        }

        /// <summary>Parses a WhatsApp DLR payload, mapping MSG91 statuses to <see cref="WhatsAppStatus"/>.</summary>
        public static IReadOnlyList<DeliveryReportUpdate> ParseWhatsApp(string body)
        {
            var updates = new List<DeliveryReportUpdate>();
            foreach (JsonElement item in EnumerateReports(body))
            {
                string? messageId = GetString(item, "id", "message_id", "messageId", "requestId", "request_id");
                if (string.IsNullOrWhiteSpace(messageId))
                {
                    continue;
                }

                string? raw = GetString(item, "status", "description", "delivery_status");
                string? canonical = MapWhatsAppStatus(raw);
                if (canonical is null)
                {
                    continue;
                }

                DateTime? when = GetDate(item, "timestamp", "date", "deliveryTime", "delivery_time");

                updates.Add(new DeliveryReportUpdate
                {
                    ProviderMessageId = messageId!,
                    Status = canonical,
                    DeliveredDate = WhatsAppStatus.IsDelivered(canonical) ? when ?? DateTime.UtcNow : null,
                    ReadDate = WhatsAppStatus.IsRead(canonical) ? when ?? DateTime.UtcNow : null,
                    ErrorMessage = WhatsAppStatus.IsFailed(canonical)
                        ? GetString(item, "description", "error", "reason")
                        : null,
                });
            }

            return updates;
        }

        // --------------------------------------------------------------- Helpers

        /// <summary>Yields each report object, whatever wrapper MSG91 used.</summary>
        private static IEnumerable<JsonElement> EnumerateReports(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                yield break;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                yield break;
            }

            using (doc)
            {
                JsonElement root = doc.RootElement;

                // Common wrappers around the report array.
                JsonElement array = FindArray(root, "data", "reports", "report", "statuses", "results");
                if (array.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement e in array.EnumerateArray())
                    {
                        yield return e;
                    }

                    yield break;
                }

                // A single object under "data" or at the root.
                if (root.ValueKind == JsonValueKind.Object)
                {
                    yield return root.TryGetProperty("data", out JsonElement data)
                                 && data.ValueKind == JsonValueKind.Object
                        ? data
                        : root;
                }
            }
        }

        /// <summary>MSG91 SMS status → canonical, or null to leave the message in flight.</summary>
        private static string? MapSmsStatus(string? raw)
        {
            string s = (raw ?? string.Empty).Trim().ToLowerInvariant();
            return s switch
            {
                "delivered" or "deliverd" or "1" => SmsStatus.Delivered,
                "failed" or "undelivered" or "rejected" or "blocked" or "expired"
                    or "ndnc" or "opted-out" or "2" or "9" or "17" => SmsStatus.Failed,
                "sent" or "3" => SmsStatus.Sent,
                _ => null,
            };
        }

        /// <summary>MSG91 WhatsApp status → canonical, or null to leave the message in flight.</summary>
        private static string? MapWhatsAppStatus(string? raw)
        {
            string s = (raw ?? string.Empty).Trim().ToLowerInvariant();
            return s switch
            {
                "read" => WhatsAppStatus.Read,
                "delivered" => WhatsAppStatus.Delivered,
                "sent" => WhatsAppStatus.Sent,
                "failed" or "undelivered" or "rejected" or "error" => WhatsAppStatus.Failed,
                _ => null,
            };
        }

        private static JsonElement FindArray(JsonElement root, params string[] names)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                return root;
            }

            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (string name in names)
                {
                    if (root.TryGetProperty(name, out JsonElement value))
                    {
                        if (value.ValueKind == JsonValueKind.Array)
                        {
                            return value;
                        }

                        // Nested one level (e.g. data.statuses).
                        if (value.ValueKind == JsonValueKind.Object)
                        {
                            foreach (string inner in names)
                            {
                                if (value.TryGetProperty(inner, out JsonElement nested)
                                    && nested.ValueKind == JsonValueKind.Array)
                                {
                                    return nested;
                                }
                            }
                        }
                    }
                }
            }

            return default;
        }

        private static string? GetString(JsonElement element, params string[] names)
        {
            if (element.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (string name in names)
            {
                if (element.TryGetProperty(name, out JsonElement value) && value.ValueKind != JsonValueKind.Null)
                {
                    return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
                }
            }

            return null;
        }

        private static DateTime? GetDate(JsonElement element, params string[] names)
        {
            string? raw = GetString(element, names);
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            // Unix epoch seconds (common in Meta/WhatsApp webhooks).
            if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long epoch))
            {
                return DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime;
            }

            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out DateTime parsed)
                ? parsed
                : null;
        }
    }
}
