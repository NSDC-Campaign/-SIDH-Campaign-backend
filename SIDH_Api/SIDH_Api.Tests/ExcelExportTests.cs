using System.Globalization;
using System.IO.Compression;
using System.Xml.Linq;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;
using SIDH_Api.DTOs;
using SIDH_Api.Helpers;
using SIDH_Api.Services.Exports;
using Xunit;

namespace SIDH_Api.Tests
{
    public class ExcelExportTests
    {
        private static readonly XNamespace Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        /// <summary>Like the web server's response: forward only, and refusing writes that would block a thread.</summary>
        private sealed class ResponseLikeStream : Stream
        {
            public MemoryStream Written { get; } = new();
            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() => throw new InvalidOperationException("Synchronous operations are disallowed.");
            public override void Write(byte[] buffer, int offset, int count) => throw new InvalidOperationException("Synchronous operations are disallowed.");
            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Written.WriteAsync(buffer, offset, count, cancellationToken);
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => Written.WriteAsync(buffer, cancellationToken);
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        private static async Task<Dictionary<string, XDocument>> Write(ExcelColumn[] columns, params object?[][] rows)
        {
            var output = new ResponseLikeStream();
            await using (ExcelWriter excel = await ExcelWriter.StartAsync(output, "List", columns))
            {
                foreach (object?[] row in rows)
                {
                    await excel.AddRowAsync(row);
                }

                await excel.FlushAsync();
                await excel.FinishAsync("A list", new (string, object?)[] { ("Rows", rows.Length) });
            }

            return Open(output.Written);
        }

        private static Dictionary<string, XDocument> Open(MemoryStream file)
        {
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
            return zip.Entries.ToDictionary(e => e.FullName, e =>
            {
                using Stream part = e.Open();
                return XDocument.Load(part);
            });
        }

        /// <summary>"B2": the second cell of the second row (the cells carry no address of their own).</summary>
        private static XElement Cell(Dictionary<string, XDocument> file, string reference) =>
            file["xl/worksheets/sheet1.xml"].Descendants(Main + "row").Single(r => (string?)r.Attribute("r") == reference[1..])
                .Elements(Main + "c").ElementAt(reference[0] - 'A');

        /// <summary>The cell's text, stored in it or once for the whole file.</summary>
        private static string Text(Dictionary<string, XDocument> file, string reference)
        {
            XElement cell = Cell(file, reference);
            return (string?)cell.Attribute("t") == "s"
                ? file["xl/sharedStrings.xml"].Descendants(Main + "si").ElementAt((int)cell.Element(Main + "v")!).Value
                : cell.Value;
        }

        [Fact]
        public async Task Every_part_is_there_and_readable_and_nothing_blocks_the_server()
        {
            var file = await Write(new ExcelColumn[] { new("Reference ID"), new("State") }, new object?[] { "R-1", "Assam" });

            foreach (XElement part in file["[Content_Types].xml"].Root!.Elements().Where(e => e.Name.LocalName == "Override"))
            {
                Assert.Contains(part.Attribute("PartName")!.Value.TrimStart('/'), file.Keys);
            }

            Assert.Equal("Reference ID", Text(file, "A1"));
            Assert.Equal("Assam", Text(file, "B2"));
        }

        [Fact]
        public async Task Numbers_dates_and_times_are_typed_and_times_are_indian()
        {
            var file = await Write(
                new ExcelColumn[] { new("Number"), new("When"), new("Day"), new("Text") },
                new object?[] { 5, new DateTime(2026, 12, 31, 20, 0, 0, 750, DateTimeKind.Utc), new DateOnly(2026, 12, 31), "007" });

            Assert.Equal("5", Cell(file, "A2").Element(Main + "v")!.Value);
            // 8 pm UTC on the 31st is half past one in the morning of 1 January in India.
            double when = double.Parse(Cell(file, "B2").Element(Main + "v")!.Value, CultureInfo.InvariantCulture);
            Assert.Equal(new DateTime(2027, 1, 1, 1, 30, 0), DateTime.FromOADate(when), TimeSpan.FromSeconds(1));
            Assert.Equal(new DateTime(2026, 12, 31).ToOADate().ToString(CultureInfo.InvariantCulture), Cell(file, "C2").Element(Main + "v")!.Value);
            Assert.Equal("007", Text(file, "D2"));
            Assert.All(new[] { "A2", "B2", "C2" }, r => Assert.Null(Cell(file, r).Attribute("t")));
        }

        [Fact]
        public async Task Text_is_never_a_formula_and_no_character_breaks_the_file()
        {
            string nasty = "=1+1 <b>&\"\u0001\uD800 _x0041_ हिन्दी 😀";
            var file = await Write(new ExcelColumn[] { new("Answer") }, new object?[] { nasty }, new object?[] { new string('x', 40_000) });

            Assert.Equal("s", (string?)Cell(file, "A2").Attribute("t"));
            Assert.Equal("inlineStr", (string?)Cell(file, "A3").Attribute("t"));
            Assert.Empty(file["xl/worksheets/sheet1.xml"].Descendants(Main + "f"));
            Assert.Equal("=1+1 <b>&\"\uFFFD _x005F_x0041_ हिन्दी 😀", Text(file, "A2"));
            Assert.Equal(32_767, Text(file, "A3").Length);
        }

        [Fact]
        public async Task The_table_covers_the_rows_and_its_headings_match_the_cells()
        {
            var file = await Write(new ExcelColumn[] { new("State"), new("state"), new("A & B\nC") }, new object?[] { "x", null, "y" }, new object?[] { "z", "", 1 });

            XElement table = file["xl/tables/table1.xml"].Root!;
            string[] names = table.Descendants(Main + "tableColumn").Select(c => c.Attribute("name")!.Value).ToArray();
            Assert.Equal("A1:C3", (string?)table.Attribute("ref"));
            Assert.Equal(new[] { "State", "state (2)", "A & B C" }, names);
            Assert.Equal(names, new[] { "A1", "B1", "C1" }.Select(r => Text(file, r)));
        }

        [Fact]
        public async Task A_column_of_many_different_texts_stops_filling_the_shared_list()
        {
            var file = await Write(new ExcelColumn[] { new("Reference ID"), new("State") },
                Enumerable.Range(1, 2500).Select(i => new object?[] { $"R-{i}", i % 2 == 0 ? "Assam" : "Goa" }).ToArray());

            Assert.Equal(2002, file["xl/sharedStrings.xml"].Descendants(Main + "si").Count());
            Assert.Equal(new[] { "R-1", "R-2500", "Assam", "Goa" }, new[] { "A2", "A2501", "B2501", "B2500" }.Select(r => Text(file, r)));
        }

        [Fact]
        public async Task An_unfinished_file_does_not_open()
        {
            var output = new ResponseLikeStream();
            await using (ExcelWriter excel = await ExcelWriter.StartAsync(output, "List", new ExcelColumn[] { new("State") }))
            {
                await excel.AddRowAsync(new object?[] { "Assam" });
                await excel.FlushAsync();
            }

            Assert.True(output.Written.Length > 0);
            Assert.Throws<InvalidDataException>(() => Open(output.Written));
        }

        [Fact]
        public async Task Every_style_used_exists()
        {
            var file = await Write(
                new ExcelColumn[] { new("Status") },
                Enum.GetValues<ExcelTone>().Select(t => new object?[] { new ExcelStatus(t.ToString(), t) }).ToArray());

            int styles = file["xl/styles.xml"].Descendants(Main + "cellXfs").Single().Elements().Count();
            Assert.All(new[] { 1, 2 }.SelectMany(n => file[$"xl/worksheets/sheet{n}.xml"].Descendants(Main + "c")),
                c => Assert.InRange((int)c.Attribute("s")!, 0, styles - 1));
        }

        // ------------------------------------------------------------ sending

        private static ListExporter Exporter(int maxRows = 1_000_000)
        {
            var settings = Substitute.For<IOptionsMonitor<ExportSettings>>();
            settings.CurrentValue.Returns(new ExportSettings { MaxRows = maxRows });
            return new ListExporter(settings, NullLogger<ListExporter>.Instance);
        }

        private static ExportPlan Plan(int rowCount, Func<CancellationToken, IAsyncEnumerable<IReadOnlyList<object?[]>>>? read = null) => new()
        {
            Title = "A list", SheetName = "List", FileName = "a-list", RowCount = rowCount,
            Columns = new ExcelColumn[] { new("Reference ID") }, Filters = new[] { ("State", "Assam") },
            ReadSlices = read ?? (_ => Slices()),
        };

        private static async IAsyncEnumerable<IReadOnlyList<object?[]>> Slices(Task? wait = null)
        {
            yield return new[] { new object?[] { "R-1" }, new object?[] { "R-2" } };
            await (wait ?? Task.CompletedTask);
            yield return new[] { new object?[] { "R-3" } };
        }

        private static HttpResponse Response(Stream body)
        {
            var context = new DefaultHttpContext();
            context.Response.Body = body;
            return context.Response;
        }

        [Fact]
        public async Task The_file_is_sent_with_its_name_filters_and_audit_record()
        {
            var body = new ResponseLikeStream();
            HttpResponse response = Response(body);
            var audit = new List<string>();

            ServiceResult<int> sent = await Exporter().SendAsync(Plan(3), response, what => { audit.Add(what); return Task.CompletedTask; }, CancellationToken.None);

            Assert.Equal(3, sent.Data);
            Assert.Equal(ExcelWriter.ContentType, response.ContentType);
            Assert.Matches(@"filename=""a-list-\d{8}-\d{4}\.xlsx""", response.Headers.ContentDisposition.ToString());
            Assert.Equal(new[] { "started; 3 row(s) expected", "3 row(s)" }, audit);
            var file = Open(body.Written);
            Assert.Equal("R-3", Text(file, "A4"));
            string about = string.Join("|", file["xl/worksheets/sheet2.xml"].Descendants(Main + "t").Select(t => t.Value));
            Assert.Contains("Rows|3|Filter: State|Assam", about);
        }

        [Theory]
        [InlineData(0, 10, "nothing to export")]
        [InlineData(11, 10, "more than 10 rows")]
        [InlineData(1_000_001, 1_000_000, "more than 10 lakh rows")]
        public async Task Nothing_or_too_much_is_refused_before_anything_is_sent(int rows, int limit, string message)
        {
            var body = new ResponseLikeStream();

            ServiceResult<int> sent = await Exporter(limit).SendAsync(Plan(rows), Response(body), _ => Task.CompletedTask, CancellationToken.None);

            Assert.False(sent.Success);
            Assert.Equal(400, sent.StatusCode);
            Assert.Contains(message, sent.Message);
            Assert.Equal(0, body.Written.Length);
        }

        [Fact]
        public async Task One_large_export_runs_at_a_time_and_small_ones_do_not_wait()
        {
            ListExporter exporter = Exporter();
            var finish = new TaskCompletionSource();
            Task<ServiceResult<int>> Send(int rows, Task? wait = null) =>
                exporter.SendAsync(Plan(rows, _ => Slices(wait)), Response(new ResponseLikeStream()), _ => Task.CompletedTask, CancellationToken.None);

            Task<ServiceResult<int>> first = Send(ListExporter.LargeRows + 1, finish.Task);
            ServiceResult<int> second = await Send(ListExporter.LargeRows + 1);
            ServiceResult<int> small = await Send(3);
            finish.SetResult();

            Assert.Equal(409, second.StatusCode);
            Assert.True(small.Success);
            Assert.True((await first).Success);
            Assert.True((await Send(ListExporter.LargeRows + 1)).Success);
        }

        [Fact]
        public async Task A_failed_large_export_does_not_block_the_next_one()
        {
            ListExporter exporter = Exporter();
            static async IAsyncEnumerable<IReadOnlyList<object?[]>> Broken()
            {
                await Task.CompletedTask;
                yield return new[] { new object?[] { "R-1" } };
                throw new InvalidOperationException("database gone");
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => exporter.SendAsync(
                Plan(ListExporter.LargeRows + 1, _ => Broken()), Response(new ResponseLikeStream()), _ => Task.CompletedTask, CancellationToken.None));

            Assert.True((await exporter.SendAsync(
                Plan(ListExporter.LargeRows + 1), Response(new ResponseLikeStream()), _ => Task.CompletedTask, CancellationToken.None)).Success);
        }

        [Fact]
        public void The_limit_never_passes_what_excel_can_hold()
        {
            Assert.Equal(1_000_000, new ExportSettings().Limit);
            Assert.Equal(ExcelWriter.MaxRows, new ExportSettings { MaxRows = 5_000_000 }.Limit);
            Assert.Equal(1, new ExportSettings { MaxRows = 0 }.Limit);
        }

        // ------------------------------------------------------------ wording, as on the page

        [Theory]
        [InlineData("ActivelySeekingEmployment", "Actively seeking employment")]
        [InlineData("IVRConsent", "IVR consent")]
        [InlineData("wage_income_band", "Wage income band")]
        [InlineData(null, "")]
        public void Questions_read_as_on_the_page(string? key, string expected) => Assert.Equal(expected, FieldWords.Key(key));

        [Fact]
        public void Answers_use_the_forms_wording_and_only_real_numbers_and_dates_are_typed()
        {
            var choices = new Dictionary<string, Dictionary<string, string>> { ["Reason"] = new() { ["1"] = "Assessment pending" }, ["Score"] = new() { ["4"] = "4", ["5"] = "5 — Very satisfied", ["3"] = "30 days" } };

            Assert.Equal("Assessment pending", FieldWords.Cell("1", "Reason", choices));
            Assert.Equal(1, FieldWords.Cell("1", "Satisfaction", choices));
            Assert.Equal(4, FieldWords.Cell("4", "Score", choices));
            Assert.Equal(5, FieldWords.Cell("5", "Score", choices));
            Assert.Equal("30 days", FieldWords.Cell("3", "Score", choices));
            Assert.Equal("Yes directly", FieldWords.Cell("YesDirectly", "Helped", choices));
            Assert.Equal(new DateOnly(2026, 12, 31), FieldWords.Cell("2026-12-31", "Joined", choices));
            Assert.Null(FieldWords.Cell("", "Joined", choices));
            Assert.All(new[] { "007", "1234567890", "12.5", "-4", "Band5", "31-12-2026" }, v => Assert.Equal(v, FieldWords.Cell(v, "Other", choices)));
        }

        [Fact]
        public void A_language_code_reads_as_its_name()
        {
            Assert.Equal("Hindi", SmsTemplateLanguageRule.NameOf("hi"));
            Assert.Equal("XX", SmsTemplateLanguageRule.NameOf("xx"));
            Assert.Null(SmsTemplateLanguageRule.NameOf(" "));
        }
    }
}
