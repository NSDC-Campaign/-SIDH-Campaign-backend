using System.Globalization;
using System.Text;
using System.Text.Json;
using SIDH_Api.DTOs.Webhooks;
using SIDH_Api.Helpers;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    /// <summary>A message a candidate sent to the WhatsApp number (only what the opt-out check needs).</summary>
    public sealed class WhatsAppInboundReply
    {
        /// <summary>The sender's WhatsApp number, digits only, when Tata includes it.</summary>
        public string? FromNumber { get; init; }

        /// <summary>The id our send returned, when the reply is to one of our messages (button tap or quoted reply).</summary>
        public string? ContextMessageId { get; init; }

        /// <summary>Typed text, button text or button payload, whichever the message has.</summary>
        public IReadOnlyList<string> Texts { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Reads Tata Tele WhatsApp webhook bodies. One URL can receive all three kinds Tata sends: status callbacks
    /// ("statuses": sent, delivered, read, failed), user messages ("messages") and account events ("type"). A body may be
    /// a single object or an array of them. Anything that cannot be read is skipped, never thrown.
    /// </summary>
    public static class TataWhatsAppWebhookParser
    {
        public static IReadOnlyList<DeliveryReportUpdate> ParseStatuses(string? body, out int unmatched)
        {
            unmatched = 0;
            var updates = new List<DeliveryReportUpdate>();
            foreach (JsonElement root in Roots(body))
            {
                if (!root.TryGetProperty("statuses", out JsonElement statuses) || statuses.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement s in statuses.EnumerateArray())
                {
                    if (s.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    string? status = MapStatus(Str(s, "status"));
                    if (status is null)
                    {
                        continue;
                    }

                    // Only our own tracking value identifies the log row; the wamid in "id" is not stored anywhere.
                    string? callback = Str(s, "custom_callback_data");
                    if (!WhatsAppCallbackData.TryParse(callback, out long logId, out long stamp))
                    {
                        unmatched++;
                        continue;
                    }

                    string? stampText = Str(s, "timestamp")
                                        ?? (s.TryGetProperty("timestamp", out JsonElement n) && n.ValueKind == JsonValueKind.Number
                                            ? n.GetRawText()
                                            : null);
                    DateTime? at = UnixTime(stampText);
                    updates.Add(new DeliveryReportUpdate
                    {
                        ProviderMessageId = callback!,
                        LogId = logId,
                        AttemptStamp = stamp,
                        Status = status,
                        DeliveredDate = status is WhatsAppStatus.Delivered or WhatsAppStatus.Read ? at : null,
                        ReadDate = status == WhatsAppStatus.Read ? at : null,
                        ErrorMessage = status == WhatsAppStatus.Failed ? FailureText(s) : null,
                    });
                }
            }

            return updates;
        }

        public static IReadOnlyList<WhatsAppInboundReply> ParseReplies(string? body)
        {
            var replies = new List<WhatsAppInboundReply>();
            foreach (JsonElement root in Roots(body))
            {
                if (!root.TryGetProperty("messages", out JsonElement messages))
                {
                    continue;
                }

                IEnumerable<JsonElement> items = messages.ValueKind switch
                {
                    JsonValueKind.Object => new[] { messages },
                    JsonValueKind.Array => messages.EnumerateArray().ToArray(),
                    _ => Array.Empty<JsonElement>(),
                };

                foreach (JsonElement m in items.Where(i => i.ValueKind == JsonValueKind.Object))
                {
                    var texts = new List<string>();
                    if (m.TryGetProperty("text", out JsonElement text) && text.ValueKind == JsonValueKind.Object)
                    {
                        Add(texts, Str(text, "body"));
                    }

                    if (m.TryGetProperty("button", out JsonElement button) && button.ValueKind == JsonValueKind.Object)
                    {
                        Add(texts, Str(button, "text"));
                        Add(texts, Str(button, "payload"));
                    }

                    if (m.TryGetProperty("interactive", out JsonElement interactive) && interactive.ValueKind == JsonValueKind.Object)
                    {
                        foreach (string kind in new[] { "button_reply", "list_reply" })
                        {
                            if (interactive.TryGetProperty(kind, out JsonElement reply) && reply.ValueKind == JsonValueKind.Object)
                            {
                                Add(texts, Str(reply, "title"));
                                Add(texts, Str(reply, "id"));
                            }
                        }
                    }

                    string? contextId = m.TryGetProperty("context", out JsonElement context) && context.ValueKind == JsonValueKind.Object
                        ? Str(context, "id")
                        : null;

                    string? from = Str(m, "from");
                    string digits = new string((from ?? string.Empty).Where(char.IsDigit).ToArray());

                    replies.Add(new WhatsAppInboundReply
                    {
                        FromNumber = digits.Length >= 8 ? digits : null,
                        ContextMessageId = string.IsNullOrWhiteSpace(contextId) ? null : contextId,
                        Texts = texts,
                    });
                }
            }

            return replies;
        }

        /// <summary>Account events ("type" envelopes such as template status updates), by type, for the log.</summary>
        public static IReadOnlyList<string> ParseEventTypes(string? body) =>
            Roots(body).Select(r => Str(r, "type")).Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!).ToList();

        /// <summary>
        /// True when the whole reply is one of the opt-out keywords. Case, punctuation and extra spaces are ignored, so
        /// "Stop.", " stop " and "STOP!" all count, but "please don't stop" does not.
        /// </summary>
        public static bool IsOptOut(string? text, IEnumerable<string> keywords)
        {
            string said = Normalise(text);
            return said.Length > 0 && keywords.Any(k => Normalise(k) == said);
        }

        private static string Normalise(string? value)
        {
            var sb = new StringBuilder();
            bool pendingSpace = false;
            foreach (char c in value ?? string.Empty)
            {
                UnicodeCategory cat = char.GetUnicodeCategory(c);
                bool keep = char.IsLetterOrDigit(c)
                            || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
                if (keep)
                {
                    if (pendingSpace && sb.Length > 0)
                    {
                        sb.Append(' ');
                    }

                    sb.Append(char.ToUpperInvariant(c));
                    pendingSpace = false;
                }
                else
                {
                    pendingSpace = true;
                }
            }

            return sb.ToString();
        }

        private static string? MapStatus(string? status) => status?.Trim().ToLowerInvariant() switch
        {
            "sent" => WhatsAppStatus.Sent,
            "delivered" => WhatsAppStatus.Delivered,
            "read" => WhatsAppStatus.Read,
            "failed" => WhatsAppStatus.Failed,
            _ => null,
        };

        private static string FailureText(JsonElement status)
        {
            if (status.TryGetProperty("errors", out JsonElement errors) && errors.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement e in errors.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object))
                {
                    string? details = e.TryGetProperty("error_data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
                        ? Str(data, "details")
                        : null;
                    string? reason = Str(e, "message") ?? details ?? Str(e, "title");
                    string code = e.TryGetProperty("code", out JsonElement c) && c.ValueKind == JsonValueKind.Number
                        ? c.GetRawText()
                        : Str(e, "code") ?? string.Empty;
                    string text = string.IsNullOrWhiteSpace(reason) ? "Not delivered" : reason.Trim();
                    string full = code.Length > 0 ? $"Tata Tele: {text} (code {code})" : $"Tata Tele: {text}";
                    return full.Length > 500 ? full[..500] : full;
                }
            }

            return "Tata Tele: Not delivered";
        }

        private static IEnumerable<JsonElement> Roots(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return Array.Empty<JsonElement>();
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(body);
                JsonElement root = doc.RootElement;
                // Cloned so the elements outlive the document.
                return root.ValueKind switch
                {
                    JsonValueKind.Object => new[] { root.Clone() },
                    JsonValueKind.Array => root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object).Select(e => e.Clone()).ToArray(),
                    _ => Array.Empty<JsonElement>(),
                };
            }
            catch (JsonException)
            {
                return Array.Empty<JsonElement>();
            }
        }

        private static DateTime? UnixTime(string? seconds) =>
            long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out long s) && s > 0
                ? DateTimeOffset.FromUnixTimeSeconds(s).UtcDateTime
                : null;

        private static void Add(List<string> texts, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                texts.Add(value);
            }
        }

        private static string? Str(JsonElement obj, string name) =>
            obj.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }
}
