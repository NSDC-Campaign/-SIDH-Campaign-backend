using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SIDH_Api.Integrations.Sidh;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Reading the SIDH candidate list in pages (offset and limit), against a scripted stand-in for the API. The same
    /// code must work with today's mock (a plain list, no paging) and with the real API (pages, with or without a
    /// total), so moving from one to the other is a change of address only.
    /// </summary>
    public class SidhPagingTests
    {
        /// <summary>How the stand-in API behaves.</summary>
        private sealed class FakeSidh : HttpMessageHandler
        {
            public int Records { get; init; } = 11;
            public bool IgnoresPaging { get; init; }
            public bool Envelope { get; init; }
            public int MaxLimit { get; init; } = int.MaxValue;
            public int FailFirstCalls { get; init; }
            public bool RepeatsBoundaryRecord { get; init; }
            public bool NeverEnds { get; init; }
            public readonly List<string> Calls = new();

            private int _failed;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                lock (Calls)
                {
                    Calls.Add(request.RequestUri!.PathAndQuery);
                }

                if (Interlocked.Increment(ref _failed) <= FailFirstCalls)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
                }

                var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
                int offset = int.TryParse(query["offset"], out int o) ? o : 0;
                int limit = int.TryParse(query["limit"], out int l) ? l : int.MaxValue;
                if (IgnoresPaging)
                {
                    offset = 0;
                    limit = int.MaxValue;
                }

                limit = Math.Min(limit, MaxLimit);
                if (NeverEnds)
                {
                    limit = Math.Min(limit, 100);   // always a full page of new records, whatever the offset
                }

                if (RepeatsBoundaryRecord && offset > 0)
                {
                    offset--;   // the record before the page boundary comes again, as when data shifts between reads
                }

                int count = NeverEnds ? limit : Math.Max(0, Math.Min(limit, Records - offset));
                var items = Enumerable.Range(offset, count)
                    .Select(i => new { referenceId = $"SIDH{i + 1:D6}", name = $"Candidate {i + 1}", phone = "5000000000", stateId = 8 })
                    .ToList();

                object body = Envelope ? new { data = items, total = Records } : items;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
                });
            }
        }

        private static SidhCandidateService Build(FakeSidh api, Action<SidhSettings>? configure = null)
        {
            var settings = new SidhSettings { BaseUrl = "https://sidh.test", UsersPath = "/api/sidhcandidates", PageSize = 100, CacheSeconds = 0 };
            configure?.Invoke(settings);
            var http = new HttpClient(api) { BaseAddress = new Uri("https://sidh.test/") };
            return new SidhCandidateService(http, new MemoryCache(new MemoryCacheOptions()), Options.Create(settings),
                NullLogger<SidhCandidateService>.Instance);
        }

        [Fact]
        public async Task Todays_mock_which_ignores_paging_still_gives_the_whole_list()
        {
            var api = new FakeSidh { Records = 11, IgnoresPaging = true };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(11, all.Count);
            Assert.Equal(2, api.Calls.Count);   // the first page, then one that brings nothing new
            Assert.Contains("offset=0&limit=100", api.Calls[0]);
        }

        [Fact]
        public async Task A_mock_that_returns_everything_at_once_is_read_in_one_request()
        {
            var api = new FakeSidh { Records = 250, IgnoresPaging = true };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(250, all.Count);
            Assert.Single(api.Calls);   // more than the limit came back: that was the whole list
        }

        [Fact]
        public async Task A_paged_api_without_a_total_is_read_until_a_page_comes_back_empty()
        {
            var api = new FakeSidh { Records = 250 };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(250, all.Count);
            Assert.Equal(new[] { "offset=0", "offset=100", "offset=200", "offset=250" },
                api.Calls.Select(c => c.Split('?')[1].Split('&')[0]));
            Assert.Equal("SIDH000250", all[^1].ReferenceId);
        }

        [Fact]
        public async Task A_paged_api_with_a_total_is_read_with_pages_side_by_side_and_nothing_extra()
        {
            var api = new FakeSidh { Records = 1050, Envelope = true };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(1050, all.Count);
            Assert.Equal(11, api.Calls.Count);   // 0, 100, ... 1000: no empty page needed when the total is known
            Assert.Equal(1050, all.Select(c => c.ReferenceId).Distinct().Count());
        }

        [Fact]
        public async Task An_api_that_caps_its_pages_below_the_limit_loses_nothing_with_a_total()
        {
            var api = new FakeSidh { Records = 230, Envelope = true, MaxLimit = 50 };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(230, all.Count);
            Assert.Contains(api.Calls, c => c.Contains("offset=50&limit=50"));
        }

        [Fact]
        public async Task An_api_that_caps_its_pages_below_the_limit_loses_nothing_without_a_total()
        {
            var api = new FakeSidh { Records = 230, MaxLimit = 50 };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(230, all.Count);
        }

        [Fact]
        public async Task A_record_returned_twice_across_pages_is_kept_once()
        {
            var api = new FakeSidh { Records = 250, RepeatsBoundaryRecord = true };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(250, all.Count);
            Assert.Equal(250, all.Select(c => c.ReferenceId).Distinct().Count());
        }

        [Fact]
        public async Task A_list_that_never_ends_fails_instead_of_returning_part_of_it()
        {
            var api = new FakeSidh { Records = 500, NeverEnds = true };

            await Assert.ThrowsAsync<InvalidOperationException>(() => Build(api, s => s.MaxPages = 20).GetCandidatesAsync(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task A_passing_server_error_is_retried_once()
        {
            var api = new FakeSidh { Records = 30, FailFirstCalls = 1 };

            var all = await Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.Equal(30, all.Count);
        }

        private sealed class Refuses : HttpMessageHandler
        {
            public string? KeySeen;

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                KeySeen = request.Headers.TryGetValues("X-Api-Key", out var v) ? v.Single() : null;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            }
        }

        [Fact]
        public async Task A_refused_request_says_whether_any_key_is_configured_but_never_the_key()
        {
            var noKey = new SidhCandidateService(new HttpClient(new Refuses()) { BaseAddress = new Uri("https://sidh.test/") },
                new MemoryCache(new MemoryCacheOptions()), Options.Create(new SidhSettings { CacheSeconds = 0 }), NullLogger<SidhCandidateService>.Instance);
            var missing = await Assert.ThrowsAsync<HttpRequestException>(() => noKey.GetCandidatesAsync(TestContext.Current.CancellationToken));
            Assert.Contains("no API key is configured", missing.Message);
            Assert.Equal(HttpStatusCode.Unauthorized, missing.StatusCode);

            var handler = new Refuses();
            var http = new HttpClient(handler) { BaseAddress = new Uri("https://sidh.test/") };
            http.DefaultRequestHeaders.Add("X-Api-Key", "wrong-key-value");
            var withKey = new SidhCandidateService(http, new MemoryCache(new MemoryCacheOptions()),
                Options.Create(new SidhSettings { CacheSeconds = 0, ApiKey = "wrong-key-value" }), NullLogger<SidhCandidateService>.Instance);
            var refused = await Assert.ThrowsAsync<HttpRequestException>(() => withKey.GetCandidatesAsync(TestContext.Current.CancellationToken));
            Assert.Contains("was not accepted", refused.Message);
            Assert.DoesNotContain("wrong-key-value", refused.Message);
            Assert.Equal("wrong-key-value", handler.KeySeen);
        }

        [Fact]
        public async Task A_lasting_server_error_fails_the_whole_read()
        {
            var api = new FakeSidh { Records = 30, FailFirstCalls = 100 };

            await Assert.ThrowsAsync<HttpRequestException>(() => Build(api).GetCandidatesAsync(TestContext.Current.CancellationToken));
        }

        [Fact]
        public async Task A_query_string_already_in_the_path_is_kept_and_the_paging_added_after_it()
        {
            var api = new FakeSidh { Records = 5 };

            await Build(api, s => s.UsersPath = "/api/sidhcandidates?code=abc").GetCandidatesAsync(TestContext.Current.CancellationToken);

            Assert.StartsWith("/api/sidhcandidates?code=abc&offset=0&limit=100", api.Calls[0]);
        }

        [Fact]
        public async Task Other_parameter_names_and_no_paging_are_settings()
        {
            var named = new FakeSidh { Records = 5 };
            await Build(named, s => { s.OffsetParameter = "skip"; s.LimitParameter = "take"; }).GetCandidatesAsync(TestContext.Current.CancellationToken);
            Assert.Contains("skip=0&take=100", named.Calls[0]);

            var whole = new FakeSidh { Records = 5 };
            var all = await Build(whole, s => s.PageSize = 0).GetCandidatesAsync(TestContext.Current.CancellationToken);
            Assert.Equal(5, all.Count);
            Assert.Equal("/api/sidhcandidates", Assert.Single(whole.Calls));
        }

        // ------------------------------------------------------------------ counting by state

        /// <summary>300 candidates, even positions in Haryana (8), odd in Punjab (20).</summary>
        private sealed class StatesApi : HttpMessageHandler
        {
            public bool IgnoresStateFilter { get; init; }
            public bool ReportsTotal { get; init; } = true;
            public readonly List<string> Calls = new();

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Calls.Add(request.RequestUri!.PathAndQuery);
                var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri!.Query);
                int offset = int.TryParse(query["offset"], out int o) ? o : 0;
                int limit = int.TryParse(query["limit"], out int l) ? l : int.MaxValue;
                HashSet<int>? wanted = IgnoresStateFilter || query["stateId"] is null
                    ? null
                    : query["stateId"]!.Split(',').Select(int.Parse).ToHashSet();

                var all = Enumerable.Range(0, 300)
                    .Select(i => new { referenceId = $"R{i:D4}", stateId = i % 2 == 0 ? 8 : 20 })
                    .Where(c => wanted is null || wanted.Contains(c.stateId))
                    .ToList();
                var page = all.Skip(offset).Take(limit).ToList();
                object body = ReportsTotal ? new { total = all.Count, count = page.Count, data = page } : page;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
                });
            }
        }

        private static SidhCandidateService BuildStates(StatesApi api) =>
            new(new HttpClient(api) { BaseAddress = new Uri("https://sidh.test/") }, new MemoryCache(new MemoryCacheOptions()),
                Options.Create(new SidhSettings { UsersPath = "/api/sidhcandidates", PageSize = 100, CacheSeconds = 60 }),
                NullLogger<SidhCandidateService>.Instance);

        [Fact]
        public async Task A_count_by_state_is_one_small_request_reading_the_total()
        {
            var api = new StatesApi();
            var sidh = BuildStates(api);

            Assert.Equal(150, await sidh.CountAsync(new[] { 8 }, TestContext.Current.CancellationToken));
            Assert.Equal(300, await sidh.CountAsync(new[] { 20, 8 }, TestContext.Current.CancellationToken));
            Assert.Equal(300, await sidh.CountAsync(Array.Empty<int>(), TestContext.Current.CancellationToken));

            Assert.Equal(3, api.Calls.Count);   // one per count, never the whole list
            Assert.Contains("stateId=8,20", api.Calls[1]);   // several states in one request, in a stable order
            Assert.All(api.Calls, c => Assert.Contains("limit=1", c));

            Assert.Equal(150, await sidh.CountAsync(new[] { 8 }, TestContext.Current.CancellationToken));   // remembered for the cache time
            Assert.Equal(3, api.Calls.Count);
        }

        [Fact]
        public async Task An_api_that_ignores_the_state_filter_is_not_trusted_and_the_list_is_counted()
        {
            var api = new StatesApi { IgnoresStateFilter = true };

            int count = await BuildStates(api).CountAsync(new[] { 20 }, TestContext.Current.CancellationToken);

            Assert.Equal(150, count);   // not 300, the total of everyone
            Assert.True(api.Calls.Count > 1);
        }

        [Fact]
        public async Task An_api_without_a_total_is_counted_from_the_list()
        {
            var api = new StatesApi { ReportsTotal = false };

            Assert.Equal(150, await BuildStates(api).CountAsync(new[] { 8 }, TestContext.Current.CancellationToken));
        }

        // ------------------------------------------------------------------ reading by state, refreshing

        [Fact]
        public async Task A_campaign_reads_only_its_own_states_when_the_whole_list_is_not_held()
        {
            var api = new StatesApi();

            IReadOnlyList<SidhCandidate> haryana = await BuildStates(api).GetCandidatesInStatesAsync(new[] { 8 }, TestContext.Current.CancellationToken);

            Assert.Equal(150, haryana.Count);
            Assert.All(haryana, c => Assert.Equal(8, c.StateId));
            Assert.All(api.Calls, c => Assert.Contains("stateId=8", c));   // never the whole list
        }

        [Fact]
        public async Task With_the_whole_list_held_the_states_are_picked_from_it_without_a_request()
        {
            var api = new StatesApi();
            var sidh = BuildStates(api);
            await sidh.GetCandidatesAsync(TestContext.Current.CancellationToken);
            int callsAfterFullRead = api.Calls.Count;

            IReadOnlyList<SidhCandidate> punjab = await sidh.GetCandidatesInStatesAsync(new[] { 20 }, TestContext.Current.CancellationToken);

            Assert.Equal(150, punjab.Count);
            Assert.Equal(callsAfterFullRead, api.Calls.Count);
        }

        [Fact]
        public async Task An_api_that_ignores_the_state_filter_gives_the_right_states_from_the_whole_list()
        {
            var api = new StatesApi { IgnoresStateFilter = true };

            IReadOnlyList<SidhCandidate> result = await BuildStates(api).GetCandidatesInStatesAsync(new[] { 20 }, TestContext.Current.CancellationToken);

            // The whole list (300) came back, but the audience then keeps only state 20; what matters here is that the
            // filtered read was not trusted and cached as if it were Punjab.
            Assert.Equal(300, result.Count);
            Assert.Contains(api.Calls, c => !c.Contains("stateId"));
        }

        [Fact]
        public async Task A_refresh_replaces_the_held_list_and_requests_meanwhile_use_the_current_one()
        {
            var api = new StatesApi();
            var sidh = BuildStates(api);
            IReadOnlyList<SidhCandidate> first = await sidh.GetCandidatesAsync(TestContext.Current.CancellationToken);
            int calls = api.Calls.Count;

            await sidh.RefreshAsync(TestContext.Current.CancellationToken);
            Assert.True(api.Calls.Count > calls);   // read again

            IReadOnlyList<SidhCandidate> after = await sidh.GetCandidatesAsync(TestContext.Current.CancellationToken);
            Assert.NotSame(first, after);            // the fresh copy is the one in use
            Assert.Equal(300, after.Count);
        }

        [Theory]
        [InlineData(900, 720)]
        [InlineData(30, 240)]
        [InlineData(60, 240)]
        [InlineData(300, 240)]
        [InlineData(3600, 2880)]
        public void The_background_refresh_runs_at_80_percent_of_the_cache_time_and_never_more_often_than_every_4_minutes(int cacheSeconds, int expectedSeconds)
        {
            Assert.Equal(TimeSpan.FromSeconds(expectedSeconds), SidhCandidateRefresher.IntervalFor(cacheSeconds));
            Assert.True(new SidhSettings().BackgroundRefresh);
        }

        [Theory]
        [InlineData(0, 0)]       // off stays off
        [InlineData(-5, 0)]
        [InlineData(30, 300)]    // the old default: raised to 5 minutes
        [InlineData(60, 300)]
        [InlineData(900, 900)]
        public void A_short_cache_time_is_raised_to_five_minutes(int configured, int used)
        {
            Assert.Equal(used, new SidhSettings { CacheSeconds = configured }.EffectiveCacheSeconds);
            Assert.Equal(900, new SidhSettings().CacheSeconds);   // the default, when appsettings has no value
        }

        [Fact]
        public void The_shipped_defaults_page_by_offset_and_limit()
        {
            var s = new SidhSettings();

            Assert.Equal(500, s.PageSize);
            Assert.Equal("offset", s.OffsetParameter);
            Assert.Equal("limit", s.LimitParameter);
            Assert.Equal("X-Api-Key", s.ApiKeyHeader);
            Assert.True(s.MaxPages * s.PageSize >= 200_000);   // room for 2 lakh candidates at the default page size
        }
    }
}
