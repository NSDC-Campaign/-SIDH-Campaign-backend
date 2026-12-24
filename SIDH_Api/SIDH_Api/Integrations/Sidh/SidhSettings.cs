namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// The SIDH candidate API (bound from the "Sidh" section). Everything that differs between the mock and the real API
    /// is a setting here, so moving from one to the other is a change of configuration, not of code.
    /// </summary>
    public class SidhSettings
    {
        /// <summary>The value of <see cref="Source"/> that reads candidates from the SIDH REST API (the mock, today).</summary>
        public const string ApiSource = "Api";

        /// <summary>The value of <see cref="Source"/> that reads candidates from dbo.NsdcCandidates (the NSDC API sync).</summary>
        public const string NsdcSource = "Nsdc";

        /// <summary>
        /// Where candidates come from: "Api" (default) reads the SIDH REST API at BaseUrl;
        /// "Nsdc" reads dbo.NsdcCandidates, filled from the NSDC API by the sync (Scripts/2026-12-11_NsdcCandidates.sql).
        /// Any other value stops the start-up (see <see cref="SourceProblem"/>).
        /// </summary>
        public string Source { get; set; } = ApiSource;

        /// <summary>
        /// Why <see cref="Source"/> cannot be used, or null when it can. Checked at start-up: an unknown value (a typing
        /// mistake, or "Database", the client's Excel file, removed in Dec 2026) would otherwise read the API at BaseUrl,
        /// which is the mock list, and campaigns would quietly run on the wrong candidates.
        /// </summary>
        public string? SourceProblem =>
            string.IsNullOrWhiteSpace(Source) || UsesNsdc || string.Equals(Source.Trim(), ApiSource, StringComparison.OrdinalIgnoreCase)
                ? null
                : $"Sidh:Source is \"{Source.Trim()}\", which is not a candidate source. Set the App Service setting Sidh__Source to "
                  + "Nsdc (the candidates synced from NSDC) or Api, and restart.";

        /// <summary>True when <see cref="Source"/> is "Nsdc" (any case).</summary>
        public bool UsesNsdc => string.Equals(Source?.Trim(), NsdcSource, StringComparison.OrdinalIgnoreCase);

        /// <summary>Base URL of the SIDH REST API. When empty (and Source is not "Nsdc"), the dev stub service is used.</summary>
        public string? BaseUrl { get; set; }

        /// <summary>
        /// Relative path of the candidate list endpoint (default "users"). It may carry a query string of its own (for
        /// example a key the API wants in the address); the paging parameters are added after it.
        /// </summary>
        public string UsersPath { get; set; } = "users";

        public string? ApiKey { get; set; }

        /// <summary>The header the API key is sent in (e.g. "Ocp-Apim-Subscription-Key" behind Azure API Management).</summary>
        public string ApiKeyHeader { get; set; } = "X-Api-Key";

        /// <summary>Seconds allowed for ONE request (one page). The whole list may take several requests.</summary>
        public int TimeoutSeconds { get; set; } = 30;

        /// <summary>The shortest cache time used (5 minutes). A lower CacheSeconds, other than 0, is raised to it.</summary>
        public const int MinimumCacheSeconds = 300;

        /// <summary>
        /// Seconds to cache the candidate list, so a single campaign send does not
        /// re-fetch the whole list once per recipient. Set to 0 to disable caching.
        /// Values between 1 and <see cref="MinimumCacheSeconds"/> are raised to it: the whole list is 2.6 lakh
        /// candidates and hundreds of requests, and re-reading it every minute kept a small App Service too busy to
        /// open database connections (logins failed with timeouts).
        /// </summary>
        public int CacheSeconds { get; set; } = 900;

        /// <summary>The cache time actually used: 0 (off), or CacheSeconds raised to at least the minimum.</summary>
        public int EffectiveCacheSeconds => CacheSeconds <= 0 ? 0 : Math.Max(CacheSeconds, MinimumCacheSeconds);

        /// <summary>
        /// Read the whole list when the API starts, and again in the background before the held copy runs out (at 80%
        /// of CacheSeconds), so users never wait for the full read. Needs "Always On" on the App Service, or the app
        /// sleeps when idle and the first visitor waits again. False: read only when a request needs it.
        /// </summary>
        public bool BackgroundRefresh { get; set; } = true;

        // ------------------------------------------------------------------ paging

        /// <summary>
        /// Candidates asked for per request (the "limit"). 0 fetches the list in one request with no paging parameters.
        /// An API that ignores the parameters and returns everything still works: that is detected and the list is
        /// taken as complete. If the API caps the page below this, it is detected from the total when the API reports
        /// one, and otherwise the fetch simply continues until a page comes back empty.
        /// </summary>
        public int PageSize { get; set; } = 500;

        /// <summary>Query parameter name for the number of records to skip.</summary>
        public string OffsetParameter { get; set; } = "offset";

        /// <summary>Query parameter name for the number of records per page.</summary>
        public string LimitParameter { get; set; } = "limit";

        /// <summary>
        /// Query parameter that filters by state (several sent comma-separated: stateId=8,20). Used to count a
        /// campaign's candidates from the API's total with one small request. Empty if the API has no such filter;
        /// counts then come from the full list. An API that ignores the parameter is detected and not trusted.
        /// </summary>
        public string? StateParameter { get; set; } = "stateId";

        /// <summary>
        /// Safety stop. More pages than this means something is wrong (a total that never ends, or an offset the API
        /// ignores); the fetch then fails rather than returning a partial list that would silently miss candidates.
        /// </summary>
        public int MaxPages { get; set; } = 1000;

        /// <summary>Pages fetched at the same time once the API has said how many records there are in total.</summary>
        public int MaxParallelRequests { get; set; } = 4;

        /// <summary>
        /// Where the records are in a wrapped response such as { "data": [...] }. Empty = found automatically (a plain
        /// list, or the first of data, items, results, records, candidates, users).
        /// </summary>
        public string? ItemsProperty { get; set; }

        /// <summary>
        /// Where the total number of records is in a wrapped response. Empty = found automatically (total, totalCount,
        /// total_count, totalRecords, totalItems, at the top or under meta/pagination). "count" is deliberately not
        /// guessed: some APIs use it for the size of the page, which would end the fetch after one page.
        /// </summary>
        public string? TotalProperty { get; set; }
    }
}
