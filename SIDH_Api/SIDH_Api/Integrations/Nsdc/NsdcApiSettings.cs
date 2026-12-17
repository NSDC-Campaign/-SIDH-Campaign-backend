namespace SIDH_Api.Integrations.Nsdc
{
    /// <summary>
    /// The NSDC PMKVY Certified Candidates API (bound from the "NsdcApi" section). The sync copies every record into
    /// dbo.NsdcCandidates twice a year, fetches the previous day's certificates every night (both only while "Automatic
    /// sync" is on), and syncs whenever a sync button is pressed; the app then reads candidates from that
    /// table (Sidh:Source = "Nsdc").
    ///
    /// Url, SecretKey and AesKey are secrets held by NSDC. They are never kept in appsettings or in git: set them as
    /// App Service settings (NsdcApi__Url, NsdcApi__SecretKey, NsdcApi__AesKey), which may be Key Vault references, and
    /// with dotnet user-secrets on a developer machine.
    /// </summary>
    public sealed class NsdcApiSettings
    {
        /// <summary>The full address of the pmkvyCertifiedCandidates endpoint (POST).</summary>
        public string? Url { get; set; }

        /// <summary>Sent in the x-secret-key header of every call.</summary>
        public string? SecretKey { get; set; }

        /// <summary>The 32-character key that decrypts the encryptedData of each response (AES-256-CBC).</summary>
        public string? AesKey { get; set; }

        /// <summary>The schemes fetched, each in full: "SP", "STT" or both.</summary>
        public string[] Schemes { get; set; } = { "SP" };

        /// <summary>Records per call. The API allows at most 500.</summary>
        public int PageSize { get; set; } = 500;

        /// <summary>Seconds allowed for one call (one page).</summary>
        public int TimeoutSeconds { get; set; } = 120;

        /// <summary>
        /// Server-side master switch for the scheduled sync. When true, the sync still runs on its own only after a user turns
        /// on "Automatic sync" on the sync page (off by default); when false, the page cannot turn it on. "Sync now" always works.
        /// </summary>
        public bool ScheduleEnabled { get; set; } = true;

        /// <summary>The months in which the scheduled full sync runs (1 = January). Default: twice a year, January and July.</summary>
        public int[] ScheduleMonths { get; set; } = { 1, 7 };

        /// <summary>The day of those months (1 to 31; a day the month does not have means its last day).</summary>
        public int ScheduleDay { get; set; } = 1;

        /// <summary>Indian time (HH:mm) at which the scheduled sync starts.</summary>
        public string ScheduleAtIst { get; set; } = "02:00";

        /// <summary>
        /// The daily sync: every night it fetches the certificates issued the day before (Indian date), for every scheme and
        /// state, so new candidates arrive the next morning. Like the full sync, it runs only while "Automatic sync" is on.
        /// A daily sync the app missed is not made up later: use "Sync by date" for those days.
        /// </summary>
        public bool DailyEnabled { get; set; } = true;

        /// <summary>Indian time (HH:mm) at which the daily sync starts.</summary>
        public string DailyAtIst { get; set; } = "02:00";

        /// <summary>
        /// A scheduled sync the app missed (it was stopped at the time) still starts when the app is back, if it is no
        /// more than this many days late. Later than that, it waits for the next scheduled date ("Sync now" still works).
        /// </summary>
        public int CatchUpDays { get; set; } = 7;

        /// <summary>A failed scheduled sync is tried again after this many minutes...</summary>
        public int RetryAfterMinutes { get; set; } = 30;

        /// <summary>...up to this many attempts for one scheduled date. Each attempt continues where the last stopped.</summary>
        public int MaxAttempts { get; set; } = 6;

        /// <summary>
        /// A sync that stopped part-way (an error, or the app restarted) is continued by the next sync of the same kind
        /// (the same schemes, and the same states) if that starts within this many hours: parts that finished are not
        /// fetched again, and the others continue from their last saved page. Later than that, it starts from page 1.
        /// </summary>
        public int ResumeWithinHours { get; set; } = 72;

        /// <summary>Records saved to the database in one go (several pages are collected first).</summary>
        public int WriteBatchSize { get; set; } = 5000;

        /// <summary>
        /// NSDC calls made at the same time: in a full sync, the pages fetched ahead (they are still saved in order); in a
        /// sync of selected states, the states fetched together. 1 to 6; lower it if NSDC's API slows down or refuses calls.
        /// </summary>
        public int Parallel { get; set; } = 3;

        /// <summary>
        /// Candidates are marked "not seen" only when a sync received at least this share of the total the API reported,
        /// so a short or broken run can never mark everyone as gone.
        /// </summary>
        public double MinShareToMarkMissing { get; set; } = 0.95;

        /// <summary>
        /// Whether candidates the API no longer returns are still used by campaigns. True until NSDC says what a record
        /// that disappears means; set it to false to leave them out.
        /// </summary>
        public bool IncludeMissingCandidates { get; set; } = true;

        /// <summary>Safety stop: more pages than this for one scheme (or one state) means something is wrong (20,000 pages = 1 crore records).</summary>
        public int MaxPages { get; set; } = 20000;

        /// <summary>Names of the required settings that are not set (names only, never values).</summary>
        public IReadOnlyList<string> MissingSettings()
        {
            var missing = new List<string>();
            if (string.IsNullOrWhiteSpace(Url)) missing.Add("NsdcApi__Url");
            if (string.IsNullOrWhiteSpace(SecretKey)) missing.Add("NsdcApi__SecretKey");
            if (string.IsNullOrWhiteSpace(AesKey)) missing.Add("NsdcApi__AesKey");
            return missing;
        }

        /// <summary>The schemes to fetch, cleaned: upper case, no blanks, no repeats.</summary>
        public IReadOnlyList<string> CleanSchemes() =>
            (Schemes ?? Array.Empty<string>())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s.Trim().ToUpperInvariant())
                .Distinct()
                .ToList();

        /// <summary>The scheduled months, cleaned (1 to 12, sorted, no repeats).</summary>
        public IReadOnlyList<int> CleanMonths() =>
            (ScheduleMonths ?? Array.Empty<int>()).Where(m => m is >= 1 and <= 12).Distinct().OrderBy(m => m).ToList();

        /// <summary>The scheduled start time; 02:00 when the setting cannot be read.</summary>
        public TimeOnly ScheduleAt() =>
            TimeOnly.TryParse(ScheduleAtIst, System.Globalization.CultureInfo.InvariantCulture, out TimeOnly t) ? t : new TimeOnly(2, 0);

        /// <summary>The daily start time; 02:00 when the setting cannot be read.</summary>
        public TimeOnly DailyAt() =>
            TimeOnly.TryParse(DailyAtIst, System.Globalization.CultureInfo.InvariantCulture, out TimeOnly t) ? t : new TimeOnly(2, 0);

        /// <summary>The schedule in words, for the status page: "1 Jan, Apr, Jul, Oct at 02:00".</summary>
        public string ScheduleText()
        {
            IReadOnlyList<int> months = CleanMonths();
            if (months.Count == 0)
            {
                return "No month is set (NsdcApi:ScheduleMonths)";
            }

            string names = string.Join(", ", months.Select(m =>
                System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedMonthName(m)));
            return $"{Math.Clamp(ScheduleDay, 1, 31)} {names} at {ScheduleAt():HH:mm}";
        }
    }
}
