using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace SIDH_Api.Services.Exports
{
    /// <summary>A column of the exported list. <paramref name="Width"/> is in characters, as Excel counts it.</summary>
    public sealed record ExcelColumn(string Header, double Width = 18);

    public enum ExcelTone { Good, Warning, Bad, Neutral }

    /// <summary>A short status shown on a coloured background.</summary>
    public sealed record ExcelStatus(string Text, ExcelTone Tone);

    /// <summary>
    /// Writes a styled Excel file straight to a stream while the rows are being read, so a list of lakhs of rows never
    /// sits in memory. First sheet: the list, as an Excel table (coloured heading that stays in view, filter buttons,
    /// striped rows). Second sheet: what the list is, when it was made and with which filters.
    /// <para>
    /// Cells are typed: whole numbers are numbers, <see cref="DateTime"/> (UTC) becomes a real date and time in Indian
    /// time, <see cref="DateOnly"/> a real date, everything else is text. Text is written as text and never as a formula.
    /// </para>
    /// </summary>
    public sealed partial class ExcelWriter : IAsyncDisposable
    {
        /// <summary>What Excel can hold below the heading row.</summary>
        public const int MaxRows = 1_048_575;

        public const string ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

        private const int MaxCellText = 32_767;
        private const string Header = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""";
        private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        private const string RelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
        private const string PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
        private const string AboutName = "About this export";
        private const int BufferSize = 64 * 1024;

        private static readonly TimeSpan IstOffset = TimeSpan.FromMinutes(330);
        private static readonly DateTime FirstExcelDay = new(1900, 3, 1);
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        /// <summary>The cell styles, in the order they are listed in styles.xml.</summary>
        private enum Style
        {
            Default, Heading, Text, Number, DateAndTime, Date, Good, Warning, Bad, Neutral, Title, Subtitle, Label, Value,
        }

        /// <summary>
        /// Different texts of one column that are stored once and pointed to, which keeps a file of lakhs of rows small and
        /// quick to open. A column with more (reference IDs, typed answers) writes its further texts in the cells.
        /// </summary>
        private const int MaxSharedPerColumn = 2000;

        private const int MaxSharedLength = 200;

        private readonly ZipArchive _zip;
        private readonly Buffer _output;
        private readonly string _sheetName;
        private readonly List<ExcelColumn> _columns;
        private readonly Dictionary<string, int> _shared = new(StringComparer.Ordinal);
        private readonly int[] _sharedPerColumn;
        private readonly StringBuilder _pending = new(BufferSize + 4096);
        private Stream? _sheet;
        private byte[] _bytes = new byte[BufferSize * 2];

        private ExcelWriter(Buffer output, ZipArchive zip, string sheetName, IReadOnlyList<ExcelColumn> columns)
        {
            _output = output;
            _zip = zip;
            _sheetName = SheetName(sheetName);
            _columns = UniqueHeaders(columns);
            _sharedPerColumn = new int[columns.Count];
        }

        /// <summary>Rows written so far, without the heading.</summary>
        public int Rows { get; private set; }

        public static async Task<ExcelWriter> StartAsync(
            Stream output, string sheetName, IReadOnlyList<ExcelColumn> columns, CancellationToken cancellationToken = default)
        {
            ArgumentOutOfRangeException.ThrowIfZero(columns.Count);
            var buffer = new Buffer(output);
            ZipArchive zip = await ZipArchive.CreateAsync(buffer, ZipArchiveMode.Create, leaveOpen: true, entryNameEncoding: null, cancellationToken);
            var writer = new ExcelWriter(buffer, zip, sheetName, columns);
            await writer.WriteFixedPartsAsync(cancellationToken);
            await writer.OpenSheetAsync(cancellationToken);
            await writer.FlushAsync(cancellationToken);
            return writer;
        }

        public async Task AddRowAsync(IReadOnlyList<object?> values, CancellationToken cancellationToken = default)
        {
            if (_sheet is null || values.Count != _columns.Count)
            {
                throw new InvalidOperationException("The row does not fit this sheet.");
            }

            if (Rows == MaxRows)
            {
                throw new InvalidOperationException("The sheet is full.");
            }

            Rows++;
            // The cells carry no address of their own ("B2"): they simply follow each other, which Excel accepts.
            _pending.Append(CultureInfo.InvariantCulture, $"<row r=\"{Rows + 1}\">");
            for (int i = 0; i < values.Count; i++)
            {
                AppendCell(i, values[i]);
            }

            _pending.Append("</row>");
            if (_pending.Length >= BufferSize)
            {
                await WritePendingAsync(cancellationToken);
            }
        }

        /// <summary>Sends what has been written so far, so a slow list keeps the download alive.</summary>
        public async Task FlushAsync(CancellationToken cancellationToken = default)
        {
            await WritePendingAsync(cancellationToken);
            await _sheet!.FlushAsync(cancellationToken);
            await _output.FlushAsync(cancellationToken);
        }

        /// <summary>Completes the file. <paramref name="about"/>: name and value pairs for the second sheet.</summary>
        public async Task FinishAsync(string title, IReadOnlyList<(string Name, object? Value)> about, CancellationToken cancellationToken = default)
        {
            // An Excel table needs one row below its heading, even an empty one.
            int lastRow = Math.Max(Rows, 1) + 1;
            string lastColumn = ColumnName(_columns.Count - 1);
            _pending.Append("</sheetData>")
                .Append("<pageMargins left=\"0.4\" right=\"0.4\" top=\"0.5\" bottom=\"0.6\" header=\"0.3\" footer=\"0.3\"/>")
                .Append("<pageSetup paperSize=\"9\" orientation=\"landscape\" fitToWidth=\"1\" fitToHeight=\"0\"/>")
                .Append("<headerFooter><oddFooter>&amp;LPage &amp;P of &amp;N&amp;R&amp;A</oddFooter></headerFooter>")
                // Reference IDs made of digits stay text; without this Excel marks every one with a green corner.
                .Append(CultureInfo.InvariantCulture, $"<ignoredErrors><ignoredError sqref=\"A1:{lastColumn}{lastRow}\" numberStoredAsText=\"1\"/></ignoredErrors>")
                .Append("<tableParts count=\"1\"><tablePart r:id=\"rId1\"/></tableParts></worksheet>");
            await WritePendingAsync(cancellationToken);
            await _sheet!.DisposeAsync();
            _sheet = null;
            await _output.FlushAsync(cancellationToken);

            string reference = $"A1:{lastColumn}{lastRow.ToString(CultureInfo.InvariantCulture)}";
            var table = new StringBuilder(Header)
                .Append(CultureInfo.InvariantCulture, $"<table xmlns=\"{MainNs}\" id=\"1\" name=\"List\" displayName=\"List\" ref=\"{reference}\" totalsRowShown=\"0\">")
                .Append(CultureInfo.InvariantCulture, $"<autoFilter ref=\"{reference}\"/><tableColumns count=\"{_columns.Count}\">");
            for (int i = 0; i < _columns.Count; i++)
            {
                table.Append(CultureInfo.InvariantCulture, $"<tableColumn id=\"{i + 1}\" name=\"{Escape(_columns[i].Header)}\"/>");
            }

            table.Append("</tableColumns><tableStyleInfo name=\"SidhList\" showFirstColumn=\"0\" showLastColumn=\"0\" showRowStripes=\"1\" showColumnStripes=\"0\"/></table>");
            await AddAsync("xl/tables/table1.xml", table.ToString(), cancellationToken);
            await AddAsync("xl/worksheets/sheet2.xml", AboutSheet(title, about), cancellationToken);

            var shared = new StringBuilder(Header).Append(CultureInfo.InvariantCulture, $"<sst xmlns=\"{MainNs}\" uniqueCount=\"{_shared.Count}\">");
            foreach (string text in _shared.OrderBy(t => t.Value).Select(t => t.Key))
            {
                shared.Append("<si><t xml:space=\"preserve\">").Append(Escape(text)).Append("</t></si>");
            }

            await AddAsync("xl/sharedStrings.xml", shared.Append("</sst>").ToString(), cancellationToken);

            // Closing the archive writes its table of contents: only a finished file gets one.
            await _zip.DisposeAsync();
            await _output.FlushAsync(cancellationToken);
        }

        /// <summary>
        /// Lets go of an unfinished file without writing an ending to it: half a list must not open as if it were whole.
        /// </summary>
        public ValueTask DisposeAsync()
        {
            _output.Close();
            return ValueTask.CompletedTask;
        }

        // ------------------------------------------------------------------ the list

        private async Task OpenSheetAsync(CancellationToken cancellationToken)
        {
            _sheet = await _zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest).OpenAsync(cancellationToken);
            _pending.Append(Header)
                .Append(CultureInfo.InvariantCulture, $"<worksheet xmlns=\"{MainNs}\" xmlns:r=\"{RelNs}\">")
                .Append("<sheetPr><tabColor rgb=\"FF3874FF\"/><pageSetUpPr fitToPage=\"1\"/></sheetPr>")
                .Append("<sheetViews><sheetView showGridLines=\"0\" tabSelected=\"1\" workbookViewId=\"0\">")
                .Append("<pane xSplit=\"1\" ySplit=\"1\" topLeftCell=\"B2\" activePane=\"bottomRight\" state=\"frozen\"/>")
                .Append("<selection pane=\"bottomRight\" activeCell=\"B2\" sqref=\"B2\"/></sheetView></sheetViews>")
                .Append("<sheetFormatPr defaultRowHeight=\"18\" customHeight=\"1\"/><cols>");
            for (int i = 0; i < _columns.Count; i++)
            {
                _pending.Append(CultureInfo.InvariantCulture, $"<col min=\"{i + 1}\" max=\"{i + 1}\" width=\"{_columns[i].Width:0.##}\" customWidth=\"1\"/>");
            }

            _pending.Append("</cols><sheetData><row r=\"1\" ht=\"34\" customHeight=\"1\">");
            for (int i = 0; i < _columns.Count; i++)
            {
                AppendText(_pending, Style.Heading, _columns[i].Header);
            }

            _pending.Append("</row>");
        }

        private void AppendCell(int column, object? value)
        {
            switch (value)
            {
                case null or "":
                    _pending.Append(CultureInfo.InvariantCulture, $"<c s=\"{(int)Style.Text}\"/>");
                    break;
                case ExcelStatus status:
                    AppendListText(column, status.Tone switch
                    {
                        ExcelTone.Good => Style.Good,
                        ExcelTone.Warning => Style.Warning,
                        ExcelTone.Bad => Style.Bad,
                        _ => Style.Neutral,
                    }, status.Text);
                    break;
                case int or long:
                    AppendNumber(Style.Number, Convert.ToString(value, CultureInfo.InvariantCulture)!);
                    break;
                case DateTime utc:
                    // To the second: smaller parts would only show up as odd decimals.
                    AppendDate(column, Style.DateAndTime, new DateTime(utc.Ticks - utc.Ticks % TimeSpan.TicksPerSecond) + IstOffset);
                    break;
                case DateOnly day:
                    AppendDate(column, Style.Date, day.ToDateTime(TimeOnly.MinValue));
                    break;
                default:
                    AppendListText(column, Style.Text, value.ToString()!);
                    break;
            }
        }

        private void AppendDate(int column, Style style, DateTime when)
        {
            // Excel counts days from 1900 and has one day too many before March of that year.
            if (when < FirstExcelDay)
            {
                AppendListText(column, Style.Text, when.ToString("dd MMM yyyy", CultureInfo.InvariantCulture));
                return;
            }

            AppendNumber(style, when.ToOADate().ToString("0.##########", CultureInfo.InvariantCulture));
        }

        private void AppendNumber(Style style, string number) =>
            _pending.Append(CultureInfo.InvariantCulture, $"<c s=\"{(int)style}\"><v>{number}</v></c>");

        /// <summary>A text of the list: a pointer to it when it is stored once for the whole file, else the text itself.</summary>
        private void AppendListText(int column, Style style, string text)
        {
            if (!_shared.TryGetValue(text, out int index))
            {
                if (_sharedPerColumn[column] == MaxSharedPerColumn || text.Length > MaxSharedLength)
                {
                    AppendText(_pending, style, text);
                    return;
                }

                index = _shared.Count;
                _shared.Add(text, index);
                _sharedPerColumn[column]++;
            }

            _pending.Append(CultureInfo.InvariantCulture, $"<c s=\"{(int)style}\" t=\"s\"><v>{index}</v></c>");
        }

        private static void AppendText(StringBuilder to, Style style, string text) =>
            to.Append(CultureInfo.InvariantCulture, $"<c s=\"{(int)style}\" t=\"inlineStr\"><is><t xml:space=\"preserve\">")
                .Append(Escape(text)).Append("</t></is></c>");

        private async Task WritePendingAsync(CancellationToken cancellationToken)
        {
            foreach (ReadOnlyMemory<char> chunk in _pending.GetChunks())
            {
                int needed = Utf8.GetMaxByteCount(chunk.Length);
                if (_bytes.Length < needed)
                {
                    _bytes = new byte[needed];
                }

                int count = Utf8.GetBytes(chunk.Span, _bytes);
                await _sheet!.WriteAsync(_bytes.AsMemory(0, count), cancellationToken);
            }

            _pending.Clear();
        }

        // ------------------------------------------------------------------ the other parts

        private string AboutSheet(string title, IReadOnlyList<(string Name, object? Value)> about)
        {
            var sheet = new StringBuilder(Header)
                .Append(CultureInfo.InvariantCulture, $"<worksheet xmlns=\"{MainNs}\"><sheetPr><tabColor rgb=\"FF9FA6BC\"/><pageSetUpPr fitToPage=\"1\"/></sheetPr>")
                .Append("<sheetViews><sheetView showGridLines=\"0\" workbookViewId=\"0\"/></sheetViews><sheetFormatPr defaultRowHeight=\"20\" customHeight=\"1\"/>")
                .Append("<cols><col min=\"1\" max=\"1\" width=\"30\" customWidth=\"1\"/><col min=\"2\" max=\"2\" width=\"70\" customWidth=\"1\"/></cols>")
                .Append("<sheetData><row r=\"1\" ht=\"32\" customHeight=\"1\">");
            AppendText(sheet, Style.Title, title);
            sheet.Append("</row><row r=\"2\">");
            AppendText(sheet, Style.Subtitle, "SIDH Campaign Communication Platform");
            sheet.Append("</row>");

            int row = 3;
            foreach ((string name, object? value) in about)
            {
                row++;
                sheet.Append(CultureInfo.InvariantCulture, $"<row r=\"{row}\">");
                AppendText(sheet, Style.Label, name);
                string text = value switch
                {
                    DateTime utc => (utc + IstOffset).ToString("dd MMM yyyy, hh:mm tt", CultureInfo.InvariantCulture) + " (Indian time)",
                    int number => number.ToString("N0", CultureInfo.InvariantCulture),
                    _ => value?.ToString() ?? string.Empty,
                };
                AppendText(sheet, Style.Value, text);
                sheet.Append("</row>");
            }

            return sheet.Append("</sheetData><pageMargins left=\"0.5\" right=\"0.5\" top=\"0.6\" bottom=\"0.6\" header=\"0.3\" footer=\"0.3\"/>")
                .Append("<pageSetup paperSize=\"9\" orientation=\"portrait\" fitToWidth=\"1\" fitToHeight=\"0\"/>")
                .Append(CultureInfo.InvariantCulture, $"<ignoredErrors><ignoredError sqref=\"A1:B{row}\" numberStoredAsText=\"1\"/></ignoredErrors></worksheet>")
                .ToString();
        }

        private async Task WriteFixedPartsAsync(CancellationToken cancellationToken)
        {
            const string sheetType = "application/vnd.openxmlformats-officedocument.spreadsheetml";
            await AddAsync("[Content_Types].xml", $"""
                {Header}<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="{sheetType}.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="{sheetType}.worksheet+xml"/><Override PartName="/xl/worksheets/sheet2.xml" ContentType="{sheetType}.worksheet+xml"/><Override PartName="/xl/tables/table1.xml" ContentType="{sheetType}.table+xml"/><Override PartName="/xl/styles.xml" ContentType="{sheetType}.styles+xml"/><Override PartName="/xl/sharedStrings.xml" ContentType="{sheetType}.sharedStrings+xml"/></Types>
                """, cancellationToken);
            await AddAsync("_rels/.rels", $"""
                {Header}<Relationships xmlns="{PackageRelNs}"><Relationship Id="rId1" Type="{RelNs}/officeDocument" Target="xl/workbook.xml"/></Relationships>
                """, cancellationToken);
            // The heading row repeats on every printed page.
            await AddAsync("xl/workbook.xml", $"""
                {Header}<workbook xmlns="{MainNs}" xmlns:r="{RelNs}"><bookViews><workbookView activeTab="0"/></bookViews><sheets><sheet name="{Escape(_sheetName)}" sheetId="1" r:id="rId1"/><sheet name="{AboutName}" sheetId="2" r:id="rId2"/></sheets><definedNames><definedName name="_xlnm.Print_Titles" localSheetId="0">'{Escape(_sheetName.Replace("'", "''"))}'!$1:$1</definedName></definedNames></workbook>
                """, cancellationToken);
            await AddAsync("xl/_rels/workbook.xml.rels", $"""
                {Header}<Relationships xmlns="{PackageRelNs}"><Relationship Id="rId1" Type="{RelNs}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="{RelNs}/worksheet" Target="worksheets/sheet2.xml"/><Relationship Id="rId3" Type="{RelNs}/styles" Target="styles.xml"/><Relationship Id="rId4" Type="{RelNs}/sharedStrings" Target="sharedStrings.xml"/></Relationships>
                """, cancellationToken);
            await AddAsync("xl/worksheets/_rels/sheet1.xml.rels", $"""
                {Header}<Relationships xmlns="{PackageRelNs}"><Relationship Id="rId1" Type="{RelNs}/table" Target="../tables/table1.xml"/></Relationships>
                """, cancellationToken);
            await AddAsync("xl/styles.xml", Styles(), cancellationToken);
        }

        /// <summary>The website's colours. The cell styles follow the order of <see cref="Style"/>.</summary>
        private static string Styles()
        {
            static string Font(string color, double size = 11, bool bold = false) =>
                $"<font>{(bold ? "<b/>" : string.Empty)}<sz val=\"{size.ToString(CultureInfo.InvariantCulture)}\"/><color rgb=\"FF{color}\"/><name val=\"Calibri\"/><family val=\"2\"/></font>";
            static string Fill(string color) => $"<fill><patternFill patternType=\"solid\"><fgColor rgb=\"FF{color}\"/><bgColor indexed=\"64\"/></patternFill></fill>";
            static string Cell(int font, int fill = 0, int border = 0, int format = 0, string align = "vertical=\"center\"") =>
                $"<xf numFmtId=\"{format}\" fontId=\"{font}\" fillId=\"{fill}\" borderId=\"{border}\" xfId=\"0\" applyNumberFormat=\"1\" applyFont=\"1\" applyFill=\"1\" applyBorder=\"1\" applyAlignment=\"1\"><alignment {align}/></xf>";

            string[] fonts =
            {
                Font("31374A"), Font("FFFFFF", bold: true), Font("1C6C09", bold: true), Font("9B3B05", bold: true),
                Font("B81800", bold: true), Font("525B75", bold: true), Font("003CC7", 18, bold: true), Font("6E7891"),
            };
            string[] fills =
            {
                "<fill><patternFill patternType=\"none\"/></fill>", "<fill><patternFill patternType=\"gray125\"/></fill>",
                Fill("003CC7"), Fill("D9FBD0"), Fill("FFEFCA"), Fill("FFE0DB"), Fill("EFF2F6"),
            };
            const string line = "<bottom style=\"thin\"><color rgb=\"FFE3E6ED\"/></bottom>";
            string[] borders = { "<border><left/><right/><top/><bottom/><diagonal/></border>", $"<border><left/><right/><top/>{line}<diagonal/></border>" };
            const string left = "horizontal=\"left\" vertical=\"center\" indent=\"1\"";
            const string center = "horizontal=\"center\" vertical=\"center\"";
            string[] cells =
            {
                Cell(0),
                Cell(1, fill: 2, align: left + " wrapText=\"1\""),
                Cell(0, border: 1, format: 49, align: left),
                Cell(0, border: 1, format: 3, align: "horizontal=\"right\" vertical=\"center\" indent=\"1\""),
                Cell(0, border: 1, format: 164, align: left),
                Cell(0, border: 1, format: 165, align: left),
                Cell(2, fill: 3, border: 1, align: center),
                Cell(3, fill: 4, border: 1, align: center),
                Cell(4, fill: 5, border: 1, align: center),
                Cell(5, fill: 6, border: 1, align: center),
                Cell(6),
                Cell(7),
                Cell(5, border: 1, align: "vertical=\"top\""),
                Cell(0, border: 1, format: 49, align: "vertical=\"top\" wrapText=\"1\""),
            };

            return $"{Header}<styleSheet xmlns=\"{MainNs}\">"
                + "<numFmts count=\"2\"><numFmt numFmtId=\"164\" formatCode=\"dd\\ mmm\\ yyyy\\,\\ hh:mm\\ AM/PM\"/><numFmt numFmtId=\"165\" formatCode=\"dd\\ mmm\\ yyyy\"/></numFmts>"
                + $"<fonts count=\"{fonts.Length}\">{string.Concat(fonts)}</fonts>"
                + $"<fills count=\"{fills.Length}\">{string.Concat(fills)}</fills>"
                + $"<borders count=\"{borders.Length}\">{string.Concat(borders)}</borders>"
                + "<cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs>"
                + $"<cellXfs count=\"{cells.Length}\">{string.Concat(cells)}</cellXfs>"
                + "<cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles>"
                // The stripes belong to the table and not to the cells, so they stay regular after sorting and filtering.
                + "<dxfs count=\"1\"><dxf><fill><patternFill patternType=\"solid\"><fgColor rgb=\"FFF1F5FF\"/><bgColor rgb=\"FFF1F5FF\"/></patternFill></fill></dxf></dxfs>"
                + "<tableStyles count=\"1\" defaultTableStyle=\"SidhList\" defaultPivotStyle=\"PivotStyleLight16\"><tableStyle name=\"SidhList\" pivot=\"0\" count=\"1\"><tableStyleElement type=\"secondRowStripe\" dxfId=\"0\"/></tableStyle></tableStyles>"
                + "</styleSheet>";
        }

        private async Task AddAsync(string name, string content, CancellationToken cancellationToken)
        {
            await using (Stream entry = await _zip.CreateEntry(name, CompressionLevel.Optimal).OpenAsync(cancellationToken))
            {
                await entry.WriteAsync(Utf8.GetBytes(content), cancellationToken);
            }

            await _output.FlushAsync(cancellationToken);
        }

        /// <summary>
        /// Stands between the zip and the response. .NET ends each part of a zip with a write that blocks the thread, which
        /// the web server refuses; such a write waits here and goes out with the next asynchronous one.
        /// </summary>
        private sealed class Buffer : Stream
        {
            private readonly Stream _to;
            private readonly MemoryStream _held = new();

            public Buffer(Stream to) => _to = to;

            public override bool CanRead => false;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

            public override void Write(byte[] buffer, int offset, int count) => _held.Write(buffer, offset, count);
            public override void Write(ReadOnlySpan<byte> buffer) => _held.Write(buffer);
            public override void Flush() { }

            public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _held.Write(buffer.Span);
                if (_held.Length >= BufferSize)
                {
                    await SendAsync(cancellationToken);
                }
            }

            public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

            public override async Task FlushAsync(CancellationToken cancellationToken)
            {
                await SendAsync(cancellationToken);
                await _to.FlushAsync(cancellationToken);
            }

            private async Task SendAsync(CancellationToken cancellationToken)
            {
                await _to.WriteAsync(_held.GetBuffer().AsMemory(0, (int)_held.Length), cancellationToken);
                _held.SetLength(0);
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
        }

        // ------------------------------------------------------------------ names and text

        /// <summary>A table refuses two columns with the same name (capitals do not count): the second becomes "State (2)".</summary>
        private static List<ExcelColumn> UniqueHeaders(IReadOnlyList<ExcelColumn> columns)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return columns.Select(column =>
            {
                string name = LineBreaks().Replace(column.Header, " ").Trim();
                name = name.Length == 0 ? "Column" : name.Length > 200 ? name[..200] : name;
                string header = name;
                for (int n = 2; !used.Add(header); n++)
                {
                    header = $"{name} ({n})";
                }

                return column with { Header = header };
            }).ToList();
        }

        /// <summary>Excel allows 31 characters and none of : \ / ? * [ ] in a sheet's name.</summary>
        private static string SheetName(string name)
        {
            string clean = NotInSheetNames().Replace(name, " ").Trim().Trim('\'');
            clean = clean.Length > 31 ? clean[..31].Trim() : clean;
            return clean.Length == 0 || clean.Equals(AboutName, StringComparison.OrdinalIgnoreCase) ? "List" : clean;
        }

        /// <summary>0 = A, 1 = B, ... 26 = AA.</summary>
        private static string ColumnName(int index) => Providers.Sms.SmsFileWriter.ColumnName(index);

        /// <summary>Text for XML: the characters XML does not allow are left out, as they would make the file unreadable.</summary>
        private static string Escape(string text)
        {
            if (text.Length > MaxCellText)
            {
                text = text[..MaxCellText];
            }

            if (text.AsSpan().IndexOfAnyExcept(Plain) < 0)
            {
                return text;
            }

            // Excel reads _x0041_ as a character code; typed by a person it is just text.
            text = CharacterCode().Replace(text, "_x005F$0");
            var clean = new StringBuilder(text.Length + 16);
            foreach (Rune rune in text.EnumerateRunes())
            {
                switch (rune.Value)
                {
                    case '&': clean.Append("&amp;"); break;
                    case '<': clean.Append("&lt;"); break;
                    case '>': clean.Append("&gt;"); break;
                    case '"': clean.Append("&quot;"); break;
                    case '\r': break;
                    case (>= 0x20 or '\t' or '\n') and not (0xFFFE or 0xFFFF): clean.Append(rune.ToString()); break;
                }
            }

            return clean.ToString();
        }

        private static readonly System.Buffers.SearchValues<char> Plain = System.Buffers.SearchValues.Create(
            "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789 .,-/():;'+");

        [GeneratedRegex(@"[\r\n\t]+")]
        private static partial Regex LineBreaks();

        [GeneratedRegex(@"[:\\/?*\[\]\r\n\t]+")]
        private static partial Regex NotInSheetNames();

        [GeneratedRegex("_(?=x[0-9A-Fa-f]{4}_)")]
        private static partial Regex CharacterCode();
    }
}
