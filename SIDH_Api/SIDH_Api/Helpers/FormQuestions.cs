using System.Net;
using System.Text.RegularExpressions;

namespace SIDH_Api.Helpers
{
    /// <summary>One question of a form: its field name, and whether the answer is typed rather than chosen.</summary>
    public sealed record FormQuestion(string Field, bool Typed);

    /// <summary>Reads the questions, and the wording of their choices, out of a form's HTML.</summary>
    public static partial class FormQuestions
    {
        [GeneratedRegex(@"<!--.*?-->|<script\b.*?</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex NotMarkup();

        [GeneratedRegex(@"<(?<tag>input|select|textarea)\b(?<attributes>[^>]*)>", RegexOptions.IgnoreCase)]
        private static partial Regex Control();

        [GeneratedRegex(@"(?<![\w-])(?<key>name|type)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'>]+))", RegexOptions.IgnoreCase)]
        private static partial Regex NameOrType();

        // Attribute values may hold a ">" (they carry the translations), so quoted text is stepped over whole.
        private const string Attributes = @"(?<attributes>(?>[^>""']+|""[^""]*""|'[^']*')*)";

        [GeneratedRegex(@"<select\b" + Attributes + @">(?<options>.*?)</select>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex Select();

        [GeneratedRegex(@"<option\b" + Attributes + @">(?<text>[^<]*)", RegexOptions.IgnoreCase)]
        private static partial Regex Option();

        [GeneratedRegex(@"<input\b" + Attributes + @">", RegexOptions.IgnoreCase)]
        private static partial Regex Input();

        [GeneratedRegex(@"<label\b" + Attributes + @">(?<text>.*?)</label>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
        private static partial Regex Label();

        [GeneratedRegex(@"(?<![\w-])(?<key>name|type|value|id|for)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'>]+))", RegexOptions.IgnoreCase)]
        private static partial Regex ChoiceAttribute();

        [GeneratedRegex(@"<[^>]*>")]
        private static partial Regex Tag();

        [GeneratedRegex(@"\s+")]
        private static partial Regex Spaces();

        // Everything else an <input> can be (text, email, tel, number, date…) is typed by the candidate.
        private static readonly HashSet<string> NotTyped = new(StringComparer.OrdinalIgnoreCase)
        {
            "radio", "checkbox", "hidden", "submit", "button", "reset", "image", "file",
        };

        public static IReadOnlyList<FormQuestion> Read(string? html)
        {
            var questions = new List<FormQuestion>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match control in Control().Matches(NotMarkup().Replace(html ?? string.Empty, string.Empty)))
            {
                string? name = null;
                string type = "text";
                foreach (Match attribute in NameOrType().Matches(control.Groups["attributes"].Value))
                {
                    string value = WebUtility.HtmlDecode(attribute.Groups["value"].Value).Trim();
                    if (attribute.Groups["key"].Value.Equals("name", StringComparison.OrdinalIgnoreCase))
                    {
                        name ??= value;
                    }
                    else
                    {
                        type = value;
                    }
                }

                // A radio group repeats its name once per choice; the first one sets its place.
                if (string.IsNullOrEmpty(name) || !seen.Add(name))
                {
                    continue;
                }

                string tag = control.Groups["tag"].Value.ToLowerInvariant();
                questions.Add(new FormQuestion(name, tag == "textarea" || (tag == "input" && !NotTyped.Contains(type))));
            }

            return questions;
        }

        /// <summary>
        /// The wording the form shows (in English) for each choice, by question and stored value: a form may store a
        /// reason as "1" and only the form knows what 1 stands for. Covers drop-downs and radio buttons.
        /// </summary>
        public static Dictionary<string, Dictionary<string, string>> Choices(string? html)
        {
            string markup = NotMarkup().Replace(html ?? string.Empty, string.Empty);
            var choices = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);

            foreach (Match select in Select().Matches(markup))
            {
                string? field = AttributesOf(select).GetValueOrDefault("name");
                foreach (Match option in Option().Matches(select.Groups["options"].Value))
                {
                    Add(field, AttributesOf(option).GetValueOrDefault("value"), option.Groups["text"].Value);
                }
            }

            var labels = new Dictionary<string, string>();
            foreach (Match label in Label().Matches(markup))
            {
                if (AttributesOf(label).TryGetValue("for", out string? id))
                {
                    labels.TryAdd(id, label.Groups["text"].Value);
                }
            }

            foreach (Match input in Input().Matches(markup))
            {
                Dictionary<string, string> attributes = AttributesOf(input);
                if (string.Equals(attributes.GetValueOrDefault("type"), "radio", StringComparison.OrdinalIgnoreCase)
                    && attributes.TryGetValue("id", out string? id) && labels.TryGetValue(id, out string? text))
                {
                    Add(attributes.GetValueOrDefault("name"), attributes.GetValueOrDefault("value"), text);
                }
            }

            return choices;

            void Add(string? field, string? value, string text)
            {
                string wording = Spaces().Replace(WebUtility.HtmlDecode(Tag().Replace(text, " ")), " ").Trim();
                if (string.IsNullOrEmpty(field) || string.IsNullOrEmpty(value) || wording.Length == 0)
                {
                    return;
                }

                if (!choices.TryGetValue(field, out Dictionary<string, string>? values))
                {
                    choices[field] = values = new Dictionary<string, string>();
                }

                values.TryAdd(value, wording);
            }
        }

        private static Dictionary<string, string> AttributesOf(Match element)
        {
            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match attribute in ChoiceAttribute().Matches(element.Groups["attributes"].Value))
            {
                attributes.TryAdd(attribute.Groups["key"].Value, WebUtility.HtmlDecode(attribute.Groups["value"].Value).Trim());
            }

            return attributes;
        }
    }
}
