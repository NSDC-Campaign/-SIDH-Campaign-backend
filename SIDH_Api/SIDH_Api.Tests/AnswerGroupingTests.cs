using Microsoft.EntityFrameworkCore;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>The query that counts answers: grouped on a fixed length by hash, with longer answers noticed.</summary>
    public class AnswerGroupingTests
    {
        // Writes queries only; nothing connects.
        private sealed class Offline(DbContextOptions<SidhContext> options) : SidhContext(options)
        {
            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) { }
        }

        [Fact]
        public void Answers_are_grouped_as_fixed_length_text_and_longer_ones_are_counted()
        {
            using var db = new Offline(new DbContextOptionsBuilder<SidhContext>().UseSqlServer("Server=none").Options);
            string sql = db.FormResponseDetails
                .GroupBy(d => new { d.FieldName, Start = AnswerGrouping.Short(d.FieldValue) })
                .Select(g => new { g.Key.Start, Longer = g.Count(d => EF.Functions.DataLength(d.FieldValue) > AnswerGrouping.ShortBytes) })
                .GroupedByHash()
                .ToQueryString();

            Assert.Contains("AS nvarchar(200))", sql);
            Assert.Contains("DATALENGTH([f0].[FieldValue]) AS int) > 400", sql);
            Assert.EndsWith("OPTION (HASH GROUP)", AnswerGrouping.WithHint(sql));
        }

        [Theory]
        [InlineData("SELECT 1;")]
        [InlineData("-- something else\n\nSELECT 1;")]
        public void Other_queries_are_left_as_they_are(string sql) => Assert.Equal(sql, AnswerGrouping.WithHint(sql));

        [Fact]
        public void The_hint_goes_before_a_closing_semicolon() =>
            Assert.Equal("-- group-by-hash\n\nSELECT 1\nOPTION (HASH GROUP)", AnswerGrouping.WithHint("-- group-by-hash\n\nSELECT 1;\n"));
    }
}
