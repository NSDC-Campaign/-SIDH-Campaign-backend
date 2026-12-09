namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The kind of device a candidate used to open or fill a form, for the "device used" charts. Worked out from the
    /// stored "browser/OS/device" summary (<see cref="ClientPrivacy.SummariseUserAgent"/>) and, when a form link is
    /// opened, the screen size the page reports. Detection is a best guess, never certain: anything that does not clearly
    /// fit a group is Unknown rather than forced into one.
    /// </summary>
    public static class DeviceGroup
    {
        public const string Android = "Android";
        public const string Apple = "iPhone / iPad";
        public const string KeypadPhone = "Keypad phone";
        public const string Computer = "Computer";
        public const string Unknown = "Unknown";

        /// <summary>Shown in place of a device for a form an agent filled in on a call.</summary>
        public const string Agent = "Agent";

        /// <summary>Display order of the groups.</summary>
        public static readonly string[] All = { Android, Apple, KeypadPhone, Computer, Unknown };

        /// <summary>A keypad phone's screen is usually 240×320 or smaller; no smartphone is that small.</summary>
        public const int KeypadMaxScreenSide = 320;

        /// <summary>The group a stored "browser/OS/device" summary belongs to. Null or "Bot" is Unknown.</summary>
        public static string FromSummary(string? summary)
        {
            if (string.IsNullOrWhiteSpace(summary))
            {
                return Unknown;
            }

            string[] parts = summary.Split('/');
            if (parts.Length < 3)
            {
                return Unknown;
            }

            string os = parts[1];
            string device = parts[2];

            if (device == "keypad" || os is "KaiOS" or "Feature")
            {
                return KeypadPhone;
            }

            if (os == "Android")
            {
                return Android;
            }

            if (os == "iOS")
            {
                return Apple;
            }

            if (device == "desktop" && os is "Windows" or "macOS" or "Linux" or "ChromeOS")
            {
                return Computer;
            }

            return Unknown;
        }

        /// <summary>
        /// The device a form was filled on, or <see cref="Agent"/> when an agent filled it in on a call: the device then
        /// is the agent's computer, which says nothing about the candidate. "OzonetelAgent" is the pre-2026-12-09 name.
        /// </summary>
        public static string OfSubmission(string? submittedBy, string? summary) =>
            submittedBy is "Agent" or "OzonetelAgent" ? Agent : FromSummary(summary);

        /// <summary>
        /// The group for a link open: the summary first, then the screen. A device the browser text does not place, with
        /// a screen no larger than 320 pixels a side and no touch screen, is a keypad phone.
        /// </summary>
        public static string Classify(string? summary, int? screenWidth, int? screenHeight, bool? touch)
        {
            string group = FromSummary(summary);
            if (group == Unknown
                && screenWidth is > 0 && screenHeight is > 0
                && Math.Max(screenWidth.Value, screenHeight.Value) <= KeypadMaxScreenSide
                && touch != true)
            {
                return KeypadPhone;
            }

            return group;
        }

        /// <summary>Totals per group, in display order, leaving out groups with none.</summary>
        public static List<(string Group, long Count)> Tally(IEnumerable<(string? Summary, long Count)> rows)
        {
            var totals = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach ((string? summary, long count) in rows)
            {
                string group = FromSummary(summary);
                totals[group] = totals.GetValueOrDefault(group) + count;
            }

            return All.Where(totals.ContainsKey).Select(g => (g, totals[g])).ToList();
        }

        /// <summary>Totals of rows that already carry a group, in display order, leaving out groups with none.</summary>
        public static List<(string Group, long Count)> Order(IEnumerable<(string Group, long Count)> rows)
        {
            Dictionary<string, long> totals = rows
                .GroupBy(r => All.Contains(r.Group) ? r.Group : Unknown)
                .ToDictionary(g => g.Key, g => g.Sum(r => r.Count));

            return All.Where(totals.ContainsKey).Select(g => (g, totals[g])).ToList();
        }
    }
}
