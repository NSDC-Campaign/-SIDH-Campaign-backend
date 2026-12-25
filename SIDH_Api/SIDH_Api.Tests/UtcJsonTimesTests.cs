using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.Nsdc;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Times leave the API marked as UTC, so a browser in India shows Indian time and not 5:30 earlier.</summary>
    public class UtcJsonTimesTests
    {
        /// <summary>The options controllers write their responses with.</summary>
        private static JsonSerializerOptions ControllerJson()
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddControllers().AddUtcJsonTimes();
            using ServiceProvider provider = services.BuildServiceProvider();
            return provider.GetRequiredService<IOptions<JsonOptions>>().Value.JsonSerializerOptions;
        }

        private static JsonElement Json<T>(T value) => JsonSerializer.SerializeToElement(value, ControllerJson());

        [Fact]
        public void A_time_read_from_the_database_is_sent_as_utc_and_is_the_right_indian_time()
        {
            // As EF Core reads a datetime2 column: 06:30 UTC with no mark, which is 12:00 noon in India.
            var stored = new DateTime(2026, 12, 25, 6, 30, 0, DateTimeKind.Unspecified);

            string sent = Json(new CampaignSummaryResponse { CreatedDate = stored }).GetProperty("createdDate").GetString()!;

            Assert.Equal("2026-12-25T06:30:00Z", sent);
            Assert.Equal(new DateTime(2026, 12, 25, 12, 0, 0), DateTimeOffset.Parse(sent).ToOffset(TimeSpan.FromHours(5.5)).DateTime);
        }

        [Fact]
        public void A_time_already_marked_utc_is_not_changed()
        {
            var at = new DateTime(2026, 12, 25, 6, 30, 0, DateTimeKind.Utc);
            Assert.Equal("2026-12-25T06:30:00Z", Json(at).GetString());
        }

        [Fact]
        public void A_server_local_time_is_converted_not_relabelled()
        {
            var at = new DateTime(2026, 12, 25, 6, 30, 0, DateTimeKind.Utc);
            Assert.Equal("2026-12-25T06:30:00Z", Json(at.ToLocalTime()).GetString());
        }

        [Fact]
        public void An_optional_time_is_marked_when_set_and_null_when_not()
        {
            DateTime? at = new DateTime(2026, 12, 25, 6, 30, 0);
            Assert.Equal("2026-12-25T06:30:00Z", Json(new CampaignRunResponse { FinishedDate = at }).GetProperty("finishedDate").GetString());
            Assert.Equal(JsonValueKind.Null, Json(new CampaignRunResponse()).GetProperty("finishedDate").ValueKind);
        }

        [Fact]
        public void A_plain_date_stays_a_plain_date()
        {
            var status = new NsdcSyncStatusDto { TodayIst = new DateOnly(2026, 12, 25) };
            Assert.Equal("2026-12-25", Json(status).GetProperty("todayIst").GetString());
        }

        [Theory]
        [InlineData("\"2026-12-25T06:30:00\"", DateTimeKind.Unspecified)]
        [InlineData("\"2026-12-25T06:30:00Z\"", DateTimeKind.Utc)]
        public void Times_sent_to_the_api_are_read_as_before(string json, DateTimeKind kind)
        {
            DateTime read = JsonSerializer.Deserialize<DateTime>(json, ControllerJson());
            Assert.Equal(new DateTime(2026, 12, 25, 6, 30, 0), read);
            Assert.Equal(kind, read.Kind);
        }
    }
}
