using System.Text.Json;

namespace SIDH_Api.Integrations.Smartflo
{
    /// <summary>
    /// Smartflo's reference documents few response bodies, and its field names are not consistent between pages, so every
    /// read is tolerant: it looks for the name in a few likely places and spellings and returns null when it is absent.
    /// </summary>
    public static class SmartfloJson
    {
        private static readonly string[] Containers = { "data", "results", "result", "lists", "items", "records" };

        public static JsonDocument? TryParse(string? body)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            try
            {
                return JsonDocument.Parse(body);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        /// <summary>The reported success flag: true, false, or null when the response does not say ("Success" or "success", boolean or text).</summary>
        public static bool? Success(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (JsonProperty p in root.EnumerateObject())
            {
                if (!string.Equals(p.Name, "success", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                return p.Value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String when bool.TryParse(p.Value.GetString(), out bool b) => b,
                    _ => null,
                };
            }

            return null;
        }

        public static string? Message(JsonElement root) => FirstString(root, "message", "msg", "error", "detail");

        /// <summary>
        /// Every text in an error answer, as "field: reason; …" (e.g. {"errors":{"name":["The name has already been taken."]}}
        /// gives "name: The name has already been taken."). The success flag is skipped. Clipped to a readable length.
        /// </summary>
        public static string? Details(JsonElement root)
        {
            var parts = new List<string>();
            Collect(root, null, parts);
            List<string> distinct = parts.Where(p => p.Length > 0).Distinct(StringComparer.Ordinal).ToList();
            return distinct.Count == 0 ? null : Clip(MaskNumbers(string.Join("; ", distinct)), 500);
        }

        /// <summary>
        /// A refusal may quote a lead back ("9876543210 is invalid"); this text is stored and logged, so any run of 8+ digits
        /// (a phone number; IDs such as 603065 are shorter) keeps only its last four.
        /// </summary>
        public static string MaskNumbers(string text) =>
            System.Text.RegularExpressions.Regex.Replace(text, @"\d{8,}", m => new string('*', m.Length - 4) + m.Value[^4..]);

        public static string Clip(string text, int max) => text.Length <= max ? text : text[..max] + "…";

        private static void Collect(JsonElement element, string? name, List<string> parts)
        {
            if (parts.Count >= 20)
            {
                return;
            }

            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (JsonProperty p in element.EnumerateObject())
                    {
                        if (string.Equals(p.Name, "success", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(p.Name, "status", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        // Container names add nothing to the reason; a field name ("name", "field.0") does.
                        bool generic = p.Name is "message" or "msg" or "error" or "errors" or "detail" or "data" or "Message";
                        Collect(p.Value, generic ? name : p.Name, parts);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (JsonElement e in element.EnumerateArray())
                    {
                        Collect(e, name, parts);
                    }

                    break;
                case JsonValueKind.String:
                    // Smartflo HTML-escapes its messages ("&amp;", "&gt;"); the app shows plain text.
                    string? text = System.Net.WebUtility.HtmlDecode(element.GetString())?.Trim();
                    if (!string.IsNullOrEmpty(text))
                    {
                        parts.Add(name is null ? text : $"{name}: {text}");
                    }

                    break;
            }
        }

        /// <summary>The first of the named properties (any case) that holds text or a number, looking at the object and at one level of "data".</summary>
        public static string? FirstString(JsonElement element, params string[] names)
        {
            foreach (JsonElement scope in Scopes(element))
            {
                if (scope.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (string name in names)
                {
                    foreach (JsonProperty p in scope.EnumerateObject())
                    {
                        if (!string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString()))
                        {
                            return p.Value.GetString();
                        }

                        if (p.Value.ValueKind == JsonValueKind.Number)
                        {
                            return p.Value.ToString();
                        }
                    }
                }
            }

            return null;
        }

        /// <summary>Every object in the response that could be a list item: the root array, or the array under a usual container name.</summary>
        public static IEnumerable<JsonElement> Items(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement e in root.EnumerateArray())
                {
                    yield return e;
                }

                yield break;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                yield break;
            }

            foreach (JsonProperty p in root.EnumerateObject())
            {
                if (!Containers.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (p.Value.ValueKind == JsonValueKind.Array)
                {
                    foreach (JsonElement e in p.Value.EnumerateArray())
                    {
                        yield return e;
                    }
                }
                else if (p.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonElement e in Items(p.Value))
                    {
                        yield return e;
                    }
                }
            }
        }

        private static IEnumerable<JsonElement> Scopes(JsonElement element)
        {
            yield return element;

            if (element.ValueKind != JsonValueKind.Object)
            {
                yield break;
            }

            foreach (JsonProperty p in element.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.Object && Containers.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                {
                    yield return p.Value;
                }
            }
        }
    }
}
