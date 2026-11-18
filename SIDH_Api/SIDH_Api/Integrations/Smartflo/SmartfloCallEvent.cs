using System.Text.Json;
using SIDH_Api.Helpers;

namespace SIDH_Api.Integrations.Smartflo
{
    /// <summary>
    /// One call event from a Smartflo webhook, reduced to what the application keeps. Two webhooks feed it, both with
    /// call type Dialer: "Call hangup (Missed or Answered)" (how the call ended) and "Disposition Status Updated (Dialer)"
    /// (what the agent selected). Both carry the call ID and the lead's fields, so their events meet on one call.
    /// </summary>
    public sealed class SmartfloCallEvent
    {
        public string? CallId { get; init; }

        /// <summary>The SIDH reference ID, read back from the lead's custom field. Null when the event does not carry it.</summary>
        public string? ReferenceId { get; init; }

        /// <summary>The dialer campaign the call belonged to (id and/or name), as Smartflo reports it.</summary>
        public string? CampaignId { get; init; }

        public string? CampaignName { get; init; }

        public string Status { get; init; } = IvrsCallStatus.Pending;

        public bool Answered { get; init; }

        /// <summary>
        /// True when the event says how the call ended (a status, hang-up reason or answer time). A disposition event may
        /// carry none of these; its status is then a default and must not overwrite what the hangup event recorded.
        /// </summary>
        public bool HasOutcome { get; init; }

        public int? DurationSeconds { get; init; }

        public DateTime? StartedOn { get; init; }

        public DateTime? EndedOn { get; init; }

        /// <summary>The SIDH campaign number, read back from the lead's custom field (SmartfloSettings.CampaignField).</summary>
        public int? SidhCampaignId { get; init; }

        /// <summary>The network's hang-up reason as Smartflo gives it (a Q.850 code, or its key).</summary>
        public string? HangupCause { get; init; }

        /// <summary>The disposition the agent chose, when the event carries one ("Disposition Status Updated").</summary>
        public string? Disposition { get; init; }

        public string? SubDisposition { get; init; }

        /// <summary>Smartflo's ID for the agent who handled the call.</summary>
        public string? Agent { get; init; }

        // Deliberately not read: the candidate's number (call_to_number, customer_no_with_prefix) and the call
        // recording. Neither is needed, so neither is kept.
    }

    /// <summary>Turns Smartflo's call outcome fields into the application's own call statuses.</summary>
    public static class SmartfloCallStatus
    {
        /// <summary>
        /// Q.850 hangup causes that say why an unanswered call ended: 17 the person was busy; 18 and 19 no answer; 16 is a
        /// normal end (an answered call, or one hung up before it was answered); 20, 21, 27, 34, 38, 41, 42 and 47 are
        /// the number being switched off, refused, out of service or the network failing.
        /// </summary>
        public static string Map(string? callStatus, string? hangupCause, bool answered)
        {
            if (answered)
            {
                return IvrsCallStatus.Completed;
            }

            string status = (callStatus ?? string.Empty).Trim().ToLowerInvariant();

            if (status.Contains("busy"))
            {
                return IvrsCallStatus.Busy;
            }

            if (status.Contains("fail") || status.Contains("error") || status.Contains("reject") || status.Contains("cancel"))
            {
                return IvrsCallStatus.Failed;
            }

            if (status.Contains("miss") || status.Contains("no answer") || status.Contains("noanswer") || status.Contains("unanswer"))
            {
                return IvrsCallStatus.NoAnswer;
            }

            string cause = (hangupCause ?? string.Empty).Trim();
            int code = ParseLeadingNumber(cause);
            switch (code)
            {
                case 17:
                    return IvrsCallStatus.Busy;
                case 18:
                case 19:
                case 16:
                    return IvrsCallStatus.NoAnswer;
                // 1 unallocated number, 3 no route, 22 number changed, 28 invalid number format: the network says the
                // number cannot be reached. Recorded as failed only: carriers also use these for phones that are merely
                // switched off, so they never flag a number on their own (an agent's disposition does).
                case 1:
                case 3:
                case 22:
                case 28:
                case 20:
                case 21:
                case 27:
                case 34:
                case 38:
                case 41:
                case 42:
                case 47:
                    return IvrsCallStatus.Failed;
            }

            if (cause.Contains("BUSY", StringComparison.OrdinalIgnoreCase))
            {
                return IvrsCallStatus.Busy;
            }

            if (cause.Contains("NO_ANSWER", StringComparison.OrdinalIgnoreCase) || cause.Contains("NO_USER_RESPONSE", StringComparison.OrdinalIgnoreCase))
            {
                return IvrsCallStatus.NoAnswer;
            }

            // A call that ended without being answered and without a reason we recognise: unanswered.
            return IvrsCallStatus.NoAnswer;
        }

        /// <summary>A status never goes backwards: "completed" stays completed if a late "missed" event arrives out of order.</summary>
        public static bool ShouldReplace(string? current, string incoming)
        {
            return Rank(incoming) >= Rank(current);
        }

        private static int Rank(string? status)
        {
            if (IvrsCallStatus.IsCompleted(status))
            {
                return 3;
            }

            if (IvrsCallStatus.IsFailed(status) || IvrsCallStatus.IsMissed(status))
            {
                return 2;
            }

            return IvrsCallStatus.IsActive(status) || string.IsNullOrWhiteSpace(status) ? 1 : 2;
        }

        private static int ParseLeadingNumber(string text)
        {
            int i = 0;
            while (i < text.Length && char.IsDigit(text[i]))
            {
                i++;
            }

            return i > 0 && int.TryParse(text[..i], out int n) ? n : -1;
        }
    }

    /// <summary>Reads a Smartflo webhook body, JSON or form-encoded, into a <see cref="SmartfloCallEvent"/>.</summary>
    public static class SmartfloWebhookParser
    {
        public static SmartfloCallEvent? Parse(string? body, string? contentType, SmartfloSettings settings)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            Dictionary<string, JsonElement>? json = null;
            Dictionary<string, string>? form = null;
            JsonDocument? doc = null;

            try
            {
                if (body.TrimStart().StartsWith('{'))
                {
                    doc = SmartfloJson.TryParse(body);
                    if (doc is not null && doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        json = doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value, StringComparer.OrdinalIgnoreCase);
                    }
                }
                else if (contentType is null || contentType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) || body.Contains('='))
                {
                    form = System.Web.HttpUtility.ParseQueryString(body).AllKeys
                        .Where(k => k is not null)
                        .ToDictionary(k => k!, k => System.Web.HttpUtility.ParseQueryString(body)[k] ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                }

                if (json is null && form is null)
                {
                    return null;
                }

                string? Get(params string[] names)
                {
                    foreach (string name in names)
                    {
                        if (json is not null && json.TryGetValue(name, out JsonElement e))
                        {
                            string? s = e.ValueKind switch
                            {
                                JsonValueKind.String => e.GetString(),
                                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => e.ToString(),
                                _ => null,
                            };
                            if (!string.IsNullOrWhiteSpace(s) && !IsPlaceholder(s))
                            {
                                return s;
                            }
                        }

                        if (form is not null && form.TryGetValue(name, out string? f) && !string.IsNullOrWhiteSpace(f) && !IsPlaceholder(f))
                        {
                            return f;
                        }
                    }

                    return null;
                }

                string? callId = Get("call_id", "uuid");
                if (string.IsNullOrWhiteSpace(callId))
                {
                    return null;
                }

                string? leadFields = null;
                JsonElement? leadElement = null;
                if (json is not null && (json.TryGetValue("lead_fields", out JsonElement lf) || json.TryGetValue("broadcast_lead_fields", out lf)))
                {
                    if (lf.ValueKind == JsonValueKind.String)
                    {
                        leadFields = lf.GetString();
                    }
                    else
                    {
                        leadElement = lf;
                    }
                }
                else
                {
                    leadFields = Get("lead_fields", "broadcast_lead_fields");
                }

                string? reference = Clean(LeadField(leadElement, leadFields, Get,
                    settings.ReferenceField, "ReferenceId", "reference_id", "referenceid"));

                int? sidhCampaign = null;
                if (!string.IsNullOrWhiteSpace(settings.CampaignField)
                    && int.TryParse(LeadField(leadElement, leadFields, Get, settings.CampaignField, "SidhCampaign", "sidh_campaign")?.Trim(),
                        System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int sc)
                    && sc > 0)
                {
                    sidhCampaign = sc;
                }

                string? answerStamp = Get("answer_stamp");
                string? connected = Get("call_connected", "answered");
                bool answered = !string.IsNullOrWhiteSpace(answerStamp)
                    || string.Equals(connected, "true", StringComparison.OrdinalIgnoreCase)
                    || connected == "1"
                    || (Get("call_status") is { } cs && cs.Contains("answer", StringComparison.OrdinalIgnoreCase) && !cs.Contains("unanswer", StringComparison.OrdinalIgnoreCase));

                string? statusText = Get("call_status", "status");
                // Smartflo's hangup webhooks send the Q.850 code as hangup_cause_code (and its key, e.g. USER_BUSY, as
                // hangup_cause_key); the older names are read as a fallback.
                string? cause = Get("hangup_cause_code", "hangup_cause", "hangup_cause_key", "reason_key", "reason");

                int? seconds = int.TryParse(Get("billsec", "answered_seconds", "duration", "call_duration"), out int d) ? d : null;

                return new SmartfloCallEvent
                {
                    CallId = callId,
                    ReferenceId = reference,
                    CampaignId = Get("campaign_id"),
                    CampaignName = Get("campaign_name"),
                    Status = SmartfloCallStatus.Map(statusText, cause, answered),
                    Answered = answered,
                    HasOutcome = statusText is not null || cause is not null || answerStamp is not null || connected is not null,
                    DurationSeconds = seconds,
                    StartedOn = ParseTime(Get("start_stamp")),
                    EndedOn = ParseTime(Get("end_stamp")),
                    SidhCampaignId = sidhCampaign,
                    HangupCause = Short(cause, 100),
                    Disposition = Short(Get("disposition"), 100),
                    SubDisposition = Short(Get("sub_disposition"), 100),
                    Agent = Short(Get("agent", "answered_agent", "agent_id"), 50),
                };
            }
            finally
            {
                doc?.Dispose();
            }
        }

        /// <summary>
        /// One of the lead's fields, by any of its names: at the top of the payload (a flat form post), in the lead fields
        /// as an object keyed by field name ({ "field_5": "SIDH005" }), or as a list of { name, value } pairs. The lead
        /// fields may arrive as a JSON value or as JSON text inside a string.
        /// </summary>
        private static string? LeadField(JsonElement? element, string? text, Func<string[], string?> get, params string[] names)
        {
            names = names.Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();

            if (get(names) is { } direct)
            {
                return direct;
            }

            JsonElement? target = element;
            JsonDocument? owned = null;
            try
            {
                if (target is null && !string.IsNullOrWhiteSpace(text) && (text.TrimStart().StartsWith('{') || text.TrimStart().StartsWith('[')))
                {
                    owned = SmartfloJson.TryParse(text);
                    target = owned?.RootElement;
                }

                if (target is not { } root)
                {
                    return null;
                }

                if (root.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty p in root.EnumerateObject())
                    {
                        if (names.Contains(p.Name, StringComparer.OrdinalIgnoreCase) && Scalar(p.Value) is { } value)
                        {
                            return value;
                        }
                    }
                }

                if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement item in root.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            continue;
                        }

                        string? key = SmartfloJson.FirstString(item, "name", "field", "label", "key");
                        if (key is not null && names.Contains(key, StringComparer.OrdinalIgnoreCase))
                        {
                            foreach (string valueName in new[] { "value", "data" })
                            {
                                if (item.TryGetProperty(valueName, out JsonElement v) && Scalar(v) is { } value)
                                {
                                    return value;
                                }
                            }
                        }
                    }
                }

                return null;
            }
            finally
            {
                owned?.Dispose();
            }
        }

        private static string? Scalar(JsonElement value) => value.ValueKind switch
        {
            JsonValueKind.String => value.GetString() is { } s && !string.IsNullOrWhiteSpace(s) && !IsPlaceholder(s) ? s : null,
            JsonValueKind.Number => value.ToString(),
            _ => null,
        };

        /// <summary>A template variable Smartflo left unfilled, e.g. "$sub_disposition": treated as absent.</summary>
        private static bool IsPlaceholder(string value)
        {
            string v = value.Trim();
            return v.Length > 1 && v[0] == '$' && v.Skip(1).All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
        }

        private static string? Clean(string? value)
        {
            string? v = value?.Trim();
            return string.IsNullOrEmpty(v) || v.Length > 100 ? null : v;
        }

        private static string? Short(string? value, int max)
        {
            string? v = value?.Trim();
            return string.IsNullOrEmpty(v) ? null : v.Length > max ? v[..max] : v;
        }

        private static DateTime? ParseTime(string? value) =>
            DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTime t)
                ? t
                : null;
    }
}
