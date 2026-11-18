using System.Globalization;
using System.Text.Json;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Helpers;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>
    /// Translates a Meta WhatsApp Cloud API webhook payload into the neutral
    /// <see cref="DeliveryReportUpdate"/> model. Meta's payload nests status
    /// updates under entry[].changes[].value.statuses[]; an unrecognised or
    /// malformed payload yields an empty list rather than throwing, so a single
    /// odd callback never breaks the webhook.
    /// </summary>
    public static class MetaWebhookParser
    {
        /// <summary>Parses the "statuses" array(s) in a WhatsApp Cloud API webhook callback.</summary>
        public static IReadOnlyList<DeliveryReportUpdate> ParseWhatsApp(string body)
        {
            var updates = new List<DeliveryReportUpdate>();
            if (string.IsNullOrWhiteSpace(body))
            {
                return updates;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return updates;
            }

            using (doc)
            {
                if (!doc.RootElement.TryGetProperty("entry", out JsonElement entries)
                    || entries.ValueKind != JsonValueKind.Array)
                {
                    return updates;
                }

                foreach (JsonElement entry in entries.EnumerateArray())
                {
                    if (!entry.TryGetProperty("changes", out JsonElement changes) || changes.ValueKind != JsonValueKind.Array)
                    {
                        continue;
                    }

                    foreach (JsonElement change in changes.EnumerateArray())
                    {
                        if (!change.TryGetProperty("value", out JsonElement value)
                            || !value.TryGetProperty("statuses", out JsonElement statuses)
                            || statuses.ValueKind != JsonValueKind.Array)
                        {
                            // "messages" changes (inbound replies) land here too — not
                            // status updates, so intentionally skipped for delivery tracking.
                            continue;
                        }

                        foreach (JsonElement status in statuses.EnumerateArray())
                        {
                            DeliveryReportUpdate? update = ParseStatus(status);
                            if (update is not null)
                            {
                                updates.Add(update);
                            }
                        }
                    }
                }
            }

            return updates;
        }

        private static DeliveryReportUpdate? ParseStatus(JsonElement status)
        {
            string? messageId = GetString(status, "id");
            if (string.IsNullOrWhiteSpace(messageId))
            {
                return null;
            }

            string? canonical = MapStatus(GetString(status, "status"));
            if (canonical is null)
            {
                return null; // unknown / non-terminal — leave the log in flight
            }

            DateTime? when = GetUnixSeconds(status, "timestamp");

            return new DeliveryReportUpdate
            {
                ProviderMessageId = messageId,
                Status = canonical,
                DeliveredDate = WhatsAppStatus.IsDelivered(canonical) ? when ?? DateTime.UtcNow : null,
                ReadDate = WhatsAppStatus.IsRead(canonical) ? when ?? DateTime.UtcNow : null,
                ErrorMessage = WhatsAppStatus.IsFailed(canonical) ? GetFirstErrorMessage(status) : null,
            };
        }

        /// <summary>Meta's status vocabulary maps almost 1:1 onto the canonical one.</summary>
        private static string? MapStatus(string? raw)
        {
            string s = (raw ?? string.Empty).Trim().ToLowerInvariant();
            return s switch
            {
                "read" => WhatsAppStatus.Read,
                "delivered" => WhatsAppStatus.Delivered,
                "sent" => WhatsAppStatus.Sent,
                "failed" or "undeliverable" or "deleted" => WhatsAppStatus.Failed,
                _ => null,
            };
        }

        /// <summary>Meta reports failures as an "errors" array on the status object.</summary>
        private static string? GetFirstErrorMessage(JsonElement status)
        {
            if (!status.TryGetProperty("errors", out JsonElement errors) || errors.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (JsonElement error in errors.EnumerateArray())
            {
                string? title = GetString(error, "title");
                string? message = GetString(error, "message");
                string? code = GetString(error, "code");
                string text = message ?? title ?? "WhatsApp delivery failed.";
                return string.IsNullOrWhiteSpace(code) ? text : $"{text} (code {code})";
            }

            return null;
        }

        private static string? GetString(JsonElement element, string name)
        {
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out JsonElement value))
            {
                return null;
            }

            return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
        }

        /// <summary>Meta reports status timestamps as Unix epoch seconds, as a string.</summary>
        private static DateTime? GetUnixSeconds(JsonElement element, string name)
        {
            string? raw = GetString(element, name);
            return long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long epoch)
                ? DateTimeOffset.FromUnixTimeSeconds(epoch).UtcDateTime
                : null;
        }
    }
}
