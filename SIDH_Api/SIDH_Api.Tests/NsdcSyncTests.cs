using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using NSubstitute;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Nsdc;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Services;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Test data for the NSDC API: a fake key and an encrypted response built the way NSDC builds it.</summary>
    internal static class NsdcFakes
    {
        public const string AesKey = "0123456789abcdef0123456789ABCDEF"; // 32 characters, test only

        /// <summary>A 200 response body: the payload encrypted with AES-256-CBC, hex encoded, with a fresh IV.</summary>
        public static string Response(object payload, string key = AesKey)
        {
            byte[] iv = RandomNumberGenerator.GetBytes(16);
            using Aes aes = Aes.Create();
            aes.Key = Encoding.UTF8.GetBytes(key);
            byte[] cipher = aes.EncryptCbc(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload)), iv, PaddingMode.PKCS7);
            return JsonSerializer.Serialize(new
            {
                success = true,
                statusCode = 200,
                message = "ok",
                encryptedData = Convert.ToHexString(cipher).ToLowerInvariant(),
                iv = Convert.ToHexString(iv).ToLowerInvariant(),
            });
        }

        public static object Page(int page, int totalRecords, int totalPages, params object[] records) => new
        {
            data = records,
            pagination = new { page, pageSize = 500, totalRecords, totalPages },
        };
    }

    public class NsdcApiClientTests
    {
        [Fact]
        public void A_response_is_decrypted_and_read()
        {
            string body = NsdcFakes.Response(NsdcFakes.Page(2, 1234, 3,
                new { candidateId = "CAN1", batchId = "B1", candidateName = "Test One", phone = 9876543210L, canState = "Punjab", canStateId = 3, firstCertifiedDate = "2025-11-14" },
                new { CANDIDATEID = "CAN2", batchId = (string?)null, phone = "" }));

            NsdcPage page = NsdcApiClient.ParseResponse(body, NsdcFakes.AesKey, "SP", 2);

            Assert.Equal(2, page.Page);
            Assert.Equal(1234, page.TotalRecords);
            Assert.Equal(3, page.TotalPages);
            Assert.Equal(2, page.Records.Count);
            NsdcRecord first = page.Records[0];
            Assert.Equal("CAN1", first.CandidateId);
            Assert.Equal("9876543210", first.Phone);      // a number keeps its digits
            Assert.Equal("3", first.CanStateId);
            Assert.Equal("Test One", first.CandidateName);
            Assert.Equal("CAN2", page.Records[1].CandidateId); // names are matched ignoring case
            Assert.Null(page.Records[1].BatchId);
            Assert.Null(page.Records[1].Phone);           // empty text is null
        }

        [Fact]
        public void A_wrong_key_stops_the_sync_rather_than_retrying()
        {
            string body = NsdcFakes.Response(NsdcFakes.Page(1, 0, 0));

            var ex = Assert.Throws<NsdcApiException>(() =>
                NsdcApiClient.ParseResponse(body, "ffffffffffffffffffffffffffffffff", "SP", 1));

            Assert.False(ex.Retryable);
            Assert.Contains("AesKey", ex.Message);
        }

        [Fact]
        public void A_key_that_is_not_32_characters_is_refused()
        {
            var ex = Assert.Throws<NsdcApiException>(() => NsdcApiClient.Decrypt("00", "00", "short"));
            Assert.False(ex.Retryable);
        }

        [Fact]
        public void A_refusal_in_a_200_response_is_not_retried()
        {
            var ex = Assert.Throws<NsdcApiException>(() =>
                NsdcApiClient.ParseResponse("{\"success\":false,\"message\":\"Invalid scheme\"}", NsdcFakes.AesKey, "XX", 1));

            Assert.False(ex.Retryable);
            Assert.Contains("Invalid scheme", ex.Message);
        }

        private static NsdcApiClient Client(FakeHandler handler) => new(
            new HttpClient(handler),
            Substitute.For<IOptionsMonitor<NsdcApiSettings>>().Configure(new NsdcApiSettings
            {
                Url = "https://nsdc.test/api/v2/sidintegration/pmkvyCertifiedCandidates",
                SecretKey = "test-secret",
                AesKey = NsdcFakes.AesKey,
            }));

        [Fact]
        public async Task A_call_sends_the_secret_header_and_the_paging_body()
        {
            var handler = new FakeHandler(HttpStatusCode.OK, NsdcFakes.Response(NsdcFakes.Page(4, 10, 5)));

            NsdcPage page = await Client(handler).FetchPageAsync("STT", null, null, null, 4, TestContext.Current.CancellationToken);

            Assert.Equal(4, page.Page);
            Assert.Equal(HttpMethod.Post, handler.Method);
            Assert.Equal("test-secret", handler.SecretHeader);
            using JsonDocument sent = JsonDocument.Parse(handler.Body!);
            Assert.Equal("STT", sent.RootElement.GetProperty("scheme").GetString());
            Assert.Equal(4, sent.RootElement.GetProperty("page").GetInt32());
            Assert.Equal(500, sent.RootElement.GetProperty("pageSize").GetInt32());
            Assert.False(sent.RootElement.TryGetProperty("state", out _));    // every state
            Assert.False(sent.RootElement.TryGetProperty("fromDate", out _)); // no date filter: always the full list
        }

        [Fact]
        public async Task A_state_sync_sends_one_state_as_the_filter()
        {
            var handler = new FakeHandler(HttpStatusCode.OK, NsdcFakes.Response(NsdcFakes.Page(1, 10, 1)));

            await Client(handler).FetchPageAsync("SP", " UTTARAKHAND ", null, null, 1, TestContext.Current.CancellationToken);

            using JsonDocument sent = JsonDocument.Parse(handler.Body!);
            Assert.Equal("UTTARAKHAND", sent.RootElement.GetProperty("state").GetString());
            Assert.Equal("SP", sent.RootElement.GetProperty("scheme").GetString());
        }

        [Fact]
        public async Task A_sync_by_date_sends_the_certificate_dates()
        {
            var handler = new FakeHandler(HttpStatusCode.OK, NsdcFakes.Response(NsdcFakes.Page(1, 10, 1)));

            await Client(handler).FetchPageAsync("SP", "UTTARAKHAND", new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 5), 1, TestContext.Current.CancellationToken);

            using JsonDocument sent = JsonDocument.Parse(handler.Body!);
            Assert.Equal("2026-11-01", sent.RootElement.GetProperty("fromDate").GetString());
            Assert.Equal("2026-12-05", sent.RootElement.GetProperty("toDate").GetString());
            Assert.Equal("UTTARAKHAND", sent.RootElement.GetProperty("state").GetString());
            Assert.Equal(1, sent.RootElement.GetProperty("page").GetInt32());
        }

        [Fact]
        public void A_refusal_by_a_firewall_in_front_of_the_api_says_so()
        {
            using var response = new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("<html><head><title>403 Forbidden</title></head><body></body></html>", Encoding.UTF8, "text/html"),
            };
            response.Headers.TryAddWithoutValidation("Server", "awselb/2.0");

            string text = NsdcApiClient.ErrorMessage("<html><head><title>403 Forbidden</title></head><body></body></html>", response);
            Assert.Contains("an HTML page \"403 Forbidden\" from server \"awselb/2.0\"", text);
            Assert.Contains("firewall or load balancer", text);

            // NSDC's own JSON error is shown as it is.
            using var json = new HttpResponseMessage(HttpStatusCode.Forbidden);
            Assert.Equal("Invalid secret key", NsdcApiClient.ErrorMessage("{\"success\":false,\"message\":\"Invalid secret key\"}", json));

            using var gateway = new HttpResponseMessage(HttpStatusCode.BadGateway);
            Assert.Contains("an empty reply", NsdcApiClient.ErrorMessage("", gateway));
            Assert.Contains("may be down", NsdcApiClient.ErrorMessage("", gateway));
        }

        [Fact]
        public void Sync_by_date_accepts_only_a_sensible_range()
        {
            var today = new DateOnly(2026, 12, 15);
            Assert.Null(NsdcSyncService.CheckDates(null, null, today));                                            // not limited by date
            Assert.Null(NsdcSyncService.CheckDates(new DateOnly(2026, 10, 1), today, today));                       // up to today
            Assert.Null(NsdcSyncService.CheckDates(today, today, today));                                           // one day
            Assert.Null(NsdcSyncService.CheckDates(new DateOnly(2025, 12, 15), today, today));                      // exactly 12 months
            Assert.Contains("both", NsdcSyncService.CheckDates(new DateOnly(2026, 10, 1), null, today));
            Assert.Contains("both", NsdcSyncService.CheckDates(null, today, today));
            Assert.Contains("on or before", NsdcSyncService.CheckDates(today, new DateOnly(2026, 12, 1), today));
            Assert.Contains("later than today", NsdcSyncService.CheckDates(new DateOnly(2026, 12, 1), today.AddDays(1), today));
            Assert.Contains("12 months", NsdcSyncService.CheckDates(new DateOnly(2025, 12, 14), today, today));

            // Indian date: 19:00 UTC on 14 Dec is already 15 Dec in India.
            Assert.Equal(today, NsdcSyncService.TodayIst(new DateTime(2026, 12, 14, 19, 0, 0)));
            Assert.Equal("1 Nov 2026 to 15 Dec 2026", NsdcSyncService.DatesText(new DateOnly(2026, 11, 1), today));
            Assert.Null(NsdcSyncService.DatesText(null, null));
        }

        [Theory]
        [InlineData(HttpStatusCode.InternalServerError, true)]
        [InlineData(HttpStatusCode.BadGateway, true)]
        [InlineData(HttpStatusCode.Forbidden, false)]
        [InlineData(HttpStatusCode.BadRequest, false)]
        public async Task Server_errors_are_retried_and_refusals_are_not(HttpStatusCode code, bool retryable)
        {
            var handler = new FakeHandler(code, "{\"success\":false,\"message\":\"Something\"}");

            var ex = await Assert.ThrowsAsync<NsdcApiException>(() =>
                Client(handler).FetchPageAsync("SP", null, null, null, 1, TestContext.Current.CancellationToken));

            Assert.Equal(retryable, ex.Retryable);
            Assert.Contains(((int)code).ToString(), ex.Message);
            Assert.DoesNotContain("test-secret", ex.Message);
        }

        [Fact]
        public async Task Missing_settings_are_named_without_calling()
        {
            var handler = new FakeHandler(HttpStatusCode.OK, "{}");
            var client = new NsdcApiClient(new HttpClient(handler),
                Substitute.For<IOptionsMonitor<NsdcApiSettings>>().Configure(new NsdcApiSettings { Url = "https://x.test" }));

            var ex = await Assert.ThrowsAsync<NsdcApiException>(() => client.FetchPageAsync("SP", null, null, null, 1, TestContext.Current.CancellationToken));

            Assert.Contains("NsdcApi__SecretKey", ex.Message);
            Assert.Contains("NsdcApi__AesKey", ex.Message);
            Assert.Null(handler.Method);
        }

        internal sealed class FakeHandler : HttpMessageHandler
        {
            private readonly HttpStatusCode _code;
            private readonly string _response;

            public FakeHandler(HttpStatusCode code, string response)
            {
                _code = code;
                _response = response;
            }

            public HttpMethod? Method { get; private set; }
            public string? SecretHeader { get; private set; }
            public string? Body { get; private set; }

            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Method = request.Method;
                SecretHeader = request.Headers.TryGetValues("x-secret-key", out var values) ? values.Single() : null;
                Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
                return new HttpResponseMessage(_code) { Content = new StringContent(_response, Encoding.UTF8, "application/json") };
            }
        }
    }

    internal static class OptionsMonitorExtensions
    {
        public static IOptionsMonitor<T> Configure<T>(this IOptionsMonitor<T> monitor, T value)
        {
            monitor.CurrentValue.Returns(value);
            return monitor;
        }
    }

    public class CandidateDataProtectorTests
    {
        private static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        internal static CandidateDataProtector Create(string? key, string environment = "Production")
        {
            IHostEnvironment env = Substitute.For<IHostEnvironment>();
            env.EnvironmentName.Returns(environment);
            return new CandidateDataProtector(
                Options.Create(new CandidateDataSettings { EncryptionKey = key }),
                Options.Create(new JwtSettings { Key = "unit-test-signing-key-0123456789abcdef" }),
                env);
        }

        [Fact]
        public void A_name_round_trips_and_is_not_readable_in_storage()
        {
            CandidateDataProtector protector = Create(NewKey());

            string stored = protector.Protect("राम कुमार")!;

            Assert.StartsWith("enc1.", stored);
            Assert.DoesNotContain("राम", stored);
            Assert.Equal("राम कुमार", protector.Reveal(stored));
            Assert.NotEqual(stored, protector.Protect("राम कुमार")); // a fresh nonce each time
        }

        [Fact]
        public void Another_key_cannot_read_it()
        {
            string stored = Create(NewKey()).Protect("9876543210")!;

            Assert.Null(Create(NewKey()).Reveal(stored));
        }

        [Fact]
        public void Empty_values_stay_empty()
        {
            CandidateDataProtector protector = Create(NewKey());

            Assert.Null(protector.Protect(null));
            Assert.Null(protector.Protect(""));
            Assert.Null(protector.Reveal(null));
            Assert.Null(protector.Reveal("not encrypted"));
        }

        [Fact]
        public void Without_a_key_outside_development_nothing_is_encrypted()
        {
            CandidateDataProtector protector = Create(null);

            Assert.False(protector.IsConfigured);
            Assert.Throws<InvalidOperationException>(() => protector.Protect("x"));
            Assert.True(Create(null, "Development").IsConfigured);
        }

        [Fact]
        public void Long_damaged_and_badly_encoded_values_are_handled()
        {
            CandidateDataProtector protector = Create(NewKey());
            string longName = string.Concat(Enumerable.Repeat("नाम ", 300)); // decodes to more than fits on the stack

            string stored = protector.Protect(longName)!;
            Assert.Equal(longName, protector.Reveal(stored));

            // One character changed: the tag check fails, so nothing is returned.
            char[] chars = stored.ToCharArray();
            chars[10] = chars[10] == 'A' ? 'B' : 'A';
            Assert.Null(protector.Reveal(new string(chars)));
            Assert.Null(protector.Reveal("enc1.%%%not-base64%%%"));
            Assert.Null(protector.Reveal("enc1.AAAA"));
        }

        [Fact]
        public void Values_can_be_read_on_many_threads_at_once()
        {
            CandidateDataProtector protector = Create(NewKey());
            string[] values = Enumerable.Range(0, 2000).Select(i => "Candidate " + i).ToArray();
            string[] stored = values.Select(v => protector.Protect(v)!).ToArray();

            string?[] read = new string?[values.Length];
            Parallel.For(0, values.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => read[i] = protector.Reveal(stored[i]));

            Assert.Equal(values, read);
        }

        [Fact]
        public void A_key_of_the_wrong_length_is_refused()
        {
            Assert.Throws<InvalidOperationException>(() => Create(Convert.ToBase64String(new byte[16])));
        }

        [Fact]
        public void The_fingerprint_is_stable_keyed_and_sees_every_change()
        {
            string key = NewKey();
            CandidateDataProtector protector = Create(key);
            string?[] values = { "A", null, "9876543210" };

            Assert.Equal(protector.Fingerprint(values), Create(key).Fingerprint(values));
            Assert.NotEqual(protector.Fingerprint(values), Create(NewKey()).Fingerprint(values));
            Assert.NotEqual(protector.Fingerprint(values), protector.Fingerprint(new[] { "A", null, "9876543211" }));
            Assert.NotEqual(protector.Fingerprint(new[] { "ab", "c" }), protector.Fingerprint(new[] { "a", "bc" }));
            Assert.NotEqual(protector.Fingerprint(new string?[] { null }), protector.Fingerprint(new[] { "" }));
            Assert.Equal(32, protector.Fingerprint(values).Length);
        }
    }

    public class NsdcSyncScheduleTests
    {
        private static readonly TimeOnly TwoAm = new(2, 0);
        private static readonly int[] Quarterly = { 1, 4, 7, 10 };

        // 02:00 IST on 1 January 2027 is 20:30 UTC on 31 December 2026.
        private static readonly DateTime JanStart = new(2026, 12, 31, 20, 30, 0, DateTimeKind.Utc);

        private static NsdcSyncRun Run(string status, string trigger, DateTime finished) =>
            new() { Status = status, Trigger = trigger, CreatedAt = finished.AddMinutes(-5), FinishedAt = finished };

        private static bool Due(DateTime now, params NsdcSyncRun[] runs) =>
            NsdcSyncSchedule.ShouldStart(now, NsdcSyncSchedule.LastStartUtc(now, Quarterly, 1, TwoAm), runs, 30, 6, 7);

        [Fact]
        public void The_quarterly_start_is_two_in_the_morning_india_time_on_the_first()
        {
            Assert.Equal(JanStart, NsdcSyncSchedule.StartUtc(2027, 1, 1, TwoAm));
            Assert.Equal(new DateTime(2026, 9, 30, 20, 30, 0), NsdcSyncSchedule.LastStartUtc(new DateTime(2026, 12, 14, 6, 0, 0), Quarterly, 1, TwoAm));
            Assert.Equal(JanStart, NsdcSyncSchedule.NextStartUtc(new DateTime(2026, 12, 14, 6, 0, 0), Quarterly, 1, TwoAm));
            Assert.Equal(new DateTime(2026, 9, 30, 20, 30, 0), NsdcSyncSchedule.LastStartUtc(JanStart.AddMinutes(-1), Quarterly, 1, TwoAm));
            Assert.Equal(JanStart, NsdcSyncSchedule.LastStartUtc(JanStart, Quarterly, 1, TwoAm));
            Assert.Equal(new DateTime(2027, 3, 31, 20, 30, 0), NsdcSyncSchedule.NextStartUtc(JanStart, Quarterly, 1, TwoAm));
        }

        [Fact]
        public void A_day_the_month_does_not_have_means_its_last_day()
        {
            Assert.Equal(new DateTime(2027, 2, 28, 0, 0, 0) + TwoAm.ToTimeSpan() - NsdcSyncSchedule.IstOffset,
                NsdcSyncSchedule.NextStartUtc(JanStart, new[] { 2 }, 31, TwoAm));
        }

        [Fact]
        public void Automatic_sync_is_off_until_turned_on_and_counts_only_dates_after_that()
        {
            // Off (no row, blank or unreadable value): no scheduled sync.
            Assert.False(NsdcSyncSchedule.AutoSyncAllows(null, JanStart));
            Assert.Null(NsdcSyncService.ParseAutoSyncSince(null));
            Assert.Null(NsdcSyncService.ParseAutoSyncSince(""));
            Assert.Null(NsdcSyncService.ParseAutoSyncSince("on"));

            // Turned on before the scheduled date: that date counts.
            DateTime? since = NsdcSyncService.ParseAutoSyncSince(JanStart.AddDays(-10).ToString("O"));
            Assert.Equal(JanStart.AddDays(-10), since);
            Assert.Equal(DateTimeKind.Utc, since!.Value.Kind);
            Assert.True(NsdcSyncSchedule.AutoSyncAllows(since, JanStart));

            // Turned on after the date has passed: no catch-up sync at once; the next date counts.
            Assert.False(NsdcSyncSchedule.AutoSyncAllows(JanStart.AddHours(1), JanStart));
        }

        [Fact]
        public void No_month_means_no_scheduled_sync()
        {
            Assert.Null(NsdcSyncSchedule.LastStartUtc(JanStart, Array.Empty<int>(), 1, TwoAm));
            Assert.Null(NsdcSyncSchedule.NextStartUtc(JanStart, Array.Empty<int>(), 1, TwoAm));
            Assert.False(NsdcSyncSchedule.ShouldStart(JanStart, null, Array.Empty<NsdcSyncRun>(), 30, 6, 7));
        }

        [Fact]
        public void The_scheduled_run_starts_once_and_not_again_after_success()
        {
            Assert.False(Due(JanStart.AddMinutes(-1)));
            Assert.True(Due(JanStart.AddMinutes(1)));
            Assert.False(Due(JanStart.AddDays(20), Run(NsdcSyncStatus.Succeeded, NsdcSyncTrigger.Schedule, JanStart.AddHours(2))));
        }

        [Fact]
        public void A_manual_success_after_the_date_also_counts()
        {
            Assert.False(Due(JanStart.AddHours(3), Run(NsdcSyncStatus.Succeeded, NsdcSyncTrigger.Manual, JanStart.AddHours(1))));
        }

        [Fact]
        public void A_missed_date_is_caught_up_within_seven_days_only()
        {
            Assert.True(Due(JanStart.AddDays(6)));
            Assert.False(Due(JanStart.AddDays(8)));   // e.g. the app was first deployed long after the date
        }

        [Fact]
        public void A_failure_is_retried_after_the_wait_up_to_the_limit()
        {
            NsdcSyncRun failed = Run(NsdcSyncStatus.Failed, NsdcSyncTrigger.Schedule, JanStart.AddHours(1));
            Assert.False(Due(JanStart.AddHours(1).AddMinutes(29), failed));
            Assert.True(Due(JanStart.AddHours(1).AddMinutes(30), failed));

            NsdcSyncRun[] six = Enumerable.Range(1, 6)
                .Select(i => Run(NsdcSyncStatus.Failed, NsdcSyncTrigger.Schedule, JanStart.AddHours(i)))
                .ToArray();
            Assert.False(Due(JanStart.AddDays(1), six));
        }

        [Theory]
        [InlineData(NsdcSyncTrigger.Manual, true)]
        [InlineData(NsdcSyncTrigger.Schedule, false)]
        [InlineData(NsdcSyncTrigger.Daily, false)]
        public void Only_a_sync_started_by_a_person_stops_at_its_first_error(string trigger, bool stops)
        {
            Assert.Equal(stops, NsdcSyncTrigger.StopsAtFirstError(trigger));
        }

        [Fact]
        public void An_automatic_sync_someone_stopped_does_not_start_itself_again_for_that_date()
        {
            DateTime ended = JanStart.AddHours(1);
            Assert.False(Due(ended.AddHours(5), Run(NsdcSyncStatus.Stopped, NsdcSyncTrigger.Schedule, ended)));

            // A sync started by hand and stopped says nothing about the automatic one.
            Assert.True(Due(ended.AddMinutes(1), Run(NsdcSyncStatus.Stopped, NsdcSyncTrigger.Manual, ended)));

            // Nor does stopping the automatic full sync set off the daily one; stopping a full sync by hand does not replace it.
            var day = new DateOnly(2026, 12, 31);
            Assert.True(NsdcSyncSchedule.CoversDay(new NsdcSyncRun { Status = NsdcSyncStatus.Stopped, Trigger = NsdcSyncTrigger.Schedule }, day));
            Assert.False(NsdcSyncSchedule.CoversDay(new NsdcSyncRun { Status = NsdcSyncStatus.Stopped, Trigger = NsdcSyncTrigger.Manual }, day));
        }

        [Fact]
        public void A_stop_request_names_who_asked_and_other_notes_are_not_requests()
        {
            Assert.Equal("a.user", NsdcSyncStop.AskedBy(NsdcSyncStop.Request("a.user")));
            Assert.Null(NsdcSyncStop.AskedBy(null));
            Assert.Null(NsdcSyncStop.AskedBy(NsdcSyncStop.DoneText("a.user", 72)));
            Assert.Contains("within 72 hours", NsdcSyncStop.DoneText("a.user", 72));
        }

        [Fact]
        public void The_schedule_reads_in_words()
        {
            Assert.Equal("1 Jan, Jul at 02:00", new NsdcApiSettings().ScheduleText());
        }

        [Fact]
        public void The_daily_sync_starts_at_two_in_the_morning_india_time_for_the_day_before()
        {
            var settings = new NsdcApiSettings();
            Assert.True(settings.DailyEnabled);
            Assert.Equal(TwoAm, settings.DailyAt());

            // 16 Dec 2026, 02:00 IST = 15 Dec 20:30 UTC.
            var start = new DateTime(2026, 12, 15, 20, 30, 0);
            Assert.Equal(start, NsdcSyncSchedule.LastDailyStartUtc(start, TwoAm));
            Assert.Equal(start, NsdcSyncSchedule.LastDailyStartUtc(start.AddHours(10), TwoAm));
            Assert.Equal(start.AddDays(-1), NsdcSyncSchedule.LastDailyStartUtc(start.AddMinutes(-1), TwoAm));
            Assert.Equal(start.AddDays(1), NsdcSyncSchedule.NextDailyStartUtc(start, TwoAm));
            Assert.Equal(new DateOnly(2026, 12, 15), NsdcSyncSchedule.DailyDate(start));
        }

        [Fact]
        public void A_daily_sync_is_not_needed_when_another_sync_already_covers_the_day()
        {
            var day = new DateOnly(2026, 12, 15);
            NsdcSyncRun Dated(DateOnly from, DateOnly to, string status, string? states = null) =>
                new() { Status = status, Trigger = NsdcSyncTrigger.Manual, FromDate = from, ToDate = to, States = states };

            Assert.True(NsdcSyncSchedule.CoversDay(new NsdcSyncRun { Status = NsdcSyncStatus.Running }, day));      // a full sync
            Assert.False(NsdcSyncSchedule.CoversDay(new NsdcSyncRun { Status = NsdcSyncStatus.Failed }, day));      // ...that failed
            Assert.True(NsdcSyncSchedule.CoversDay(Dated(day.AddDays(-5), day, NsdcSyncStatus.Succeeded), day));
            Assert.False(NsdcSyncSchedule.CoversDay(Dated(day.AddDays(-5), day.AddDays(-1), NsdcSyncStatus.Succeeded), day));
            Assert.False(NsdcSyncSchedule.CoversDay(Dated(day, day, NsdcSyncStatus.Succeeded, "BIHAR"), day)); // only some states

            // The daily attempts: once, then after a failure again 30 minutes later, at most 6 times; never after success.
            var start = new DateTime(2026, 12, 15, 20, 30, 0);
            bool Due(DateTime now, params NsdcSyncRun[] runs) =>
                NsdcSyncSchedule.ShouldStart(now, start, runs, 30, 6, 1, NsdcSyncTrigger.Daily);
            NsdcSyncRun Daily(string status, DateTime finished) =>
                new() { Status = status, Trigger = NsdcSyncTrigger.Daily, FromDate = day, ToDate = day, CreatedAt = finished.AddMinutes(-5), FinishedAt = finished };

            Assert.True(Due(start));
            Assert.False(Due(start.AddMinutes(10), Daily(NsdcSyncStatus.Succeeded, start.AddMinutes(5))));
            Assert.False(Due(start.AddMinutes(20), Daily(NsdcSyncStatus.Failed, start.AddMinutes(5))));
            Assert.True(Due(start.AddMinutes(40), Daily(NsdcSyncStatus.Failed, start.AddMinutes(5))));
            NsdcSyncRun[] six = Enumerable.Range(0, 6).Select(i => Daily(NsdcSyncStatus.Failed, start.AddMinutes(5 + i * 31))).ToArray();
            Assert.False(Due(start.AddHours(5), six));
        }

        private static NsdcSyncRun Stopped(string status = NsdcSyncStatus.Failed, double hoursAgo = 1) => new()
        {
            Id = 7, Status = status, Schemes = "SP", FinishedAt = JanStart.AddHours(-hoursAgo),
        };

        private static NsdcSyncPart PartOf7(string state, string status, int? nextPage) => new()
        {
            RunId = 7, Scheme = "SP", State = state, Status = status, CycleRunId = 5,
            PassStartedAt = JanStart.AddDays(-1), NextPage = nextPage, TotalReported = 900,
            StartedAt = JanStart.AddDays(-1), FinishedAt = JanStart.AddHours(-2),
        };

        [Fact]
        public void A_full_sync_has_one_part_per_scheme_from_page_one()
        {
            List<NsdcSyncPart> parts = NsdcSyncService.PlanParts(
                9, new[] { "SP", "STT" }, Array.Empty<string>(), null, Array.Empty<NsdcSyncPart>(), new NsdcApiSettings(), JanStart);

            Assert.Equal(new[] { "SP", "STT" }, parts.Select(p => p.Scheme));
            Assert.All(parts, p =>
            {
                Assert.Equal("", p.State);
                Assert.Equal(NsdcSyncStatus.Pending, p.Status);
                Assert.Equal(1, p.NextPage);
                Assert.Equal(9, p.CycleRunId);
                Assert.Equal(JanStart, p.PassStartedAt);
            });
        }

        [Fact]
        public void A_state_sync_has_one_part_per_scheme_and_state()
        {
            List<NsdcSyncPart> parts = NsdcSyncService.PlanParts(
                9, new[] { "SP", "STT" }, new[] { "BIHAR", "PUNJAB" }, null, Array.Empty<NsdcSyncPart>(), new NsdcApiSettings(), JanStart);

            Assert.Equal(
                new[] { "SP BIHAR", "SP PUNJAB", "STT BIHAR", "STT PUNJAB" },
                parts.Select(p => $"{p.Scheme} {p.State}"));
        }

        [Fact]
        public void A_stopped_sync_carries_over_finished_parts_and_continues_the_others()
        {
            var before = new[]
            {
                PartOf7("BIHAR", NsdcSyncStatus.Succeeded, null),
                PartOf7("PUNJAB", NsdcSyncStatus.Failed, 41),
                PartOf7("GOA", NsdcSyncStatus.Running, 3), // the app restarted during it
            };

            List<NsdcSyncPart> parts = NsdcSyncService.PlanParts(
                9, new[] { "SP" }, new[] { "BIHAR", "GOA", "PUNJAB" }, Stopped(), before, new NsdcApiSettings(), JanStart);

            NsdcSyncPart bihar = parts.Single(p => p.State == "BIHAR");
            Assert.Equal(NsdcSyncStatus.Succeeded, bihar.Status); // not fetched again
            Assert.Null(bihar.NextPage);
            Assert.Equal(before[0].FinishedAt, bihar.FinishedAt);

            NsdcSyncPart punjab = parts.Single(p => p.State == "PUNJAB");
            Assert.Equal(NsdcSyncStatus.Pending, punjab.Status);
            Assert.Equal(41, punjab.NextPage);
            Assert.Equal(5, punjab.CycleRunId);                       // the same pass goes on
            Assert.Equal(before[1].PassStartedAt, punjab.PassStartedAt);

            Assert.Equal(3, parts.Single(p => p.State == "GOA").NextPage);
        }

        [Fact]
        public void A_sync_starts_from_page_one_after_success_or_too_long_a_gap()
        {
            var before = new[] { PartOf7("", NsdcSyncStatus.Failed, 1201) };

            // One stopped with "Stop sync" is continued, like one that failed.
            Assert.Equal(1201, NsdcSyncService.PlanParts(9, new[] { "SP" }, Array.Empty<string>(), Stopped(NsdcSyncStatus.Stopped), before,
                new NsdcApiSettings(), JanStart).Single().NextPage);

            foreach (NsdcSyncRun? previous in new[] { null, Stopped(NsdcSyncStatus.Succeeded), Stopped(hoursAgo: 73) })
            {
                NsdcSyncPart part = NsdcSyncService.PlanParts(
                    9, new[] { "SP" }, Array.Empty<string>(), previous, before, new NsdcApiSettings(), JanStart).Single();
                Assert.Equal(1, part.NextPage);
                Assert.Equal(9, part.CycleRunId);
            }
        }

        [Theory]
        [InlineData("  uttarakhand ", "UTTARAKHAND")]
        [InlineData("Jammu  &  Kashmir", "JAMMU & KASHMIR")]
        [InlineData(null, "")]
        public void States_are_sent_in_upper_case_with_tidy_spaces(string? given, string expected)
        {
            Assert.Equal(expected, NsdcSyncService.CleanState(given));
        }

        [Fact]
        public void Spellings_of_one_state_match_and_a_run_stores_its_states_in_order()
        {
            Assert.Equal(NsdcSyncService.StateKey("Jammu & Kashmir"), NsdcSyncService.StateKey("JAMMU AND  KASHMIR"));
            Assert.Equal("BIHAR|PUNJAB", NsdcSyncService.StatesText(new[] { "punjab", "Bihar", "PUNJAB ", " " }));
            Assert.Null(NsdcSyncService.StatesText(new[] { " " }));
            Assert.Equal(new[] { "BIHAR", "PUNJAB" }, NsdcSyncService.SplitStates("BIHAR|PUNJAB"));
            Assert.Empty(NsdcSyncService.SplitStates(null));
        }


        [Theory]
        [InlineData(73239, 73239, 0.95, true)]
        [InlineData(70000, 73239, 0.95, true)]
        [InlineData(60000, 73239, 0.95, false)]  // a short run never marks the rest as gone
        [InlineData(0, 0, 0.95, false)]           // the API reported nothing: leave the table alone
        [InlineData(100, 1000, 0.0, false)]        // the share cannot be set below one half
        public void Records_are_marked_not_seen_only_after_a_full_run(int received, int total, double share, bool expected)
        {
            Assert.Equal(expected, NsdcSyncSchedule.MayMarkMissing(received, total, share));
        }
    }

    public class NsdcCandidateMapperTests
    {
        private static readonly IReadOnlyDictionary<string, int> States =
            new Dictionary<string, int> { ["Punjab"] = 3, ["Jammu and Kashmir"] = 1, ["Odisha"] = 21 };

        private static NsdcCandidate Row(long id, string candidateId, string batch, string? certified = "2025-01-01",
            bool missing = false, string? canState = "Punjab", string? tcState = null, string? name = "N", string? phone = "9876543210") => new()
        {
            Id = id,
            Scheme = "SP",
            CandidateId = candidateId,
            BatchId = batch,
            FirstCertifiedDate = certified,
            IsMissing = missing,
            CanState = canState,
            TcState = tcState,
            NameEncrypted = name is null ? null : "enc1." + name,
            PhoneEncrypted = phone is null ? null : "enc1." + phone,
            Fingerprint = new byte[32],
        };

        // Stands in for decryption: "enc1.X" reads as X; anything else cannot be read.
        private static string? Reveal(string? stored) =>
            stored is not null && stored.StartsWith("enc1.", StringComparison.Ordinal) && stored != "enc1.BROKEN" ? stored[5..] : null;

        [Fact]
        public void A_candidate_in_two_batches_is_contacted_once_using_the_latest_certificate()
        {
            var stats = new NsdcCandidateStats();
            var result = NsdcCandidateMapper.Map(new[]
            {
                Row(1, "CAN1", "B1", "2024-05-01", name: "Old"),
                Row(2, "CAN1", "B2", "2025-06-01", name: "New"),
                Row(3, "CAN2", "B3"),
            }, States, Reveal, includeMissing: true, stats);

            Assert.Equal(2, result.Count);
            Assert.Equal("New", result.Single(c => c.ReferenceId == "CAN1").FullName);
            Assert.Equal(new DateOnly(2025, 6, 1), result.Single(c => c.ReferenceId == "CAN1").CertificationDate);
            Assert.Equal(1, stats.OtherBatches);
        }

        [Fact]
        public void Candidates_no_longer_returned_are_left_out_only_when_set()
        {
            NsdcCandidate[] rows = { Row(1, "CAN1", "B1", missing: true), Row(2, "CAN2", "B2") };

            Assert.Equal(2, NsdcCandidateMapper.Map(rows, States, Reveal, true, new NsdcCandidateStats()).Count);

            var stats = new NsdcCandidateStats();
            Assert.Equal("CAN2", NsdcCandidateMapper.Map(rows, States, Reveal, false, stats).Single().ReferenceId);
            Assert.Equal(1, stats.MissingLeftOut);
        }

        [Fact]
        public void A_batch_still_returned_wins_over_one_that_is_not()
        {
            var result = NsdcCandidateMapper.Map(new[]
            {
                Row(1, "CAN1", "B1", "2025-06-01", missing: true, name: "Gone"),
                Row(2, "CAN1", "B2", "2024-01-01", name: "Current"),
            }, States, Reveal, true, new NsdcCandidateStats());

            Assert.Equal("Current", result.Single().FullName);
        }

        [Fact]
        public void The_state_is_matched_to_the_states_list_with_the_centre_state_as_fallback()
        {
            var stats = new NsdcCandidateStats();
            var result = NsdcCandidateMapper.Map(new[]
            {
                Row(1, "A", "1", canState: "PUNJAB"),
                Row(2, "B", "2", canState: "Jammu & Kashmir"),
                Row(3, "C", "3", canState: null, tcState: "Orissa"),
                Row(4, "D", "4", canState: "Atlantis"),
            }, States, Reveal, true, stats);

            Assert.Equal(3, result[0].StateId);
            Assert.Equal("Punjab", result[0].State);
            Assert.Equal(1, result[1].StateId);
            Assert.Equal(21, result[2].StateId);
            Assert.Null(result[3].StateId);
            Assert.Equal(1, stats.UnmatchedStates["Atlantis"]);
        }

        [Fact]
        public void Phones_are_cleaned_and_unreadable_values_are_counted()
        {
            var stats = new NsdcCandidateStats();
            var result = NsdcCandidateMapper.Map(new[]
            {
                Row(1, "A", "1", phone: "919876543210"),
                Row(2, "B", "2", phone: "12345"),
                Row(3, "C", "3", phone: "BROKEN"),
                Row(4, "D", "4", phone: null),
            }, States, Reveal, true, stats);

            Assert.Equal("+919876543210", result[0].MobileNumber);
            Assert.Null(result[1].MobileNumber);
            Assert.Null(result[2].MobileNumber);
            Assert.Null(result[3].MobileNumber);
            Assert.Equal(1, stats.BadPhone);
            Assert.Equal(1, stats.Unreadable);
            Assert.All(result, c => Assert.Null(c.LanguagePreference)); // NSDC holds none: the state's language is used
        }
    }
}
