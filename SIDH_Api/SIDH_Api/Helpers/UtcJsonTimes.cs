using System.Text.Json;
using System.Text.Json.Serialization;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Every time in the database is UTC, but SQL Server's datetime2 does not say so, and a time read from it was sent as
    /// "2026-12-25T06:30:00". A browser takes that as its own local time, so an Indian user saw every such time 5 hours
    /// 30 minutes early. Times in API responses now end in "Z", and the browser shows them in the user's own time.
    /// Plain dates (DateOnly, or text such as "2026-12-25") are not touched, and nor are times the API receives.
    /// </summary>
    public sealed class UtcDateTimeConverter : JsonConverter<DateTime>
    {
        public override DateTime Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.GetDateTime();

        public override void Write(Utf8JsonWriter writer, DateTime value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Kind == DateTimeKind.Local
                ? value.ToUniversalTime()
                : DateTime.SpecifyKind(value, DateTimeKind.Utc));
    }

    public static class UtcJsonTimes
    {
        /// <summary>Marks the times in controller responses as UTC (see <see cref="UtcDateTimeConverter"/>).</summary>
        public static IMvcBuilder AddUtcJsonTimes(this IMvcBuilder builder) =>
            builder.AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new UtcDateTimeConverter()));
    }
}
