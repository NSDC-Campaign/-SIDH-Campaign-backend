using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace SIDH_Api.Services.Providers.Sms
{
    /// <summary>
    /// Builds the Excel file for Tata Tele's bulk SMS upload, in memory only: one sheet, no header row, the mobile number
    /// (91 and ten digits, as a number) in column A and the template's values as text in columns B, C, ... in the order
    /// $1, $2, ... The parts are laid out as Excel itself saves them (text in the shared strings table), like the sample
    /// file Tata Tele accepts. Rows are compressed as they are added, so 1.5 lakh rows take a few MB of memory.
    /// </summary>
    public sealed class SmsFileWriter : IDisposable
    {
        private const string Header = """<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""";
        private const string MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        // A zip file takes one part at a time, but rows and their text grow side by side: each is kept compressed on its
        // own and copied into the zip at the end.
        private readonly Part _rows = new();
        private readonly Part _strings = new();
        private int _stringCount;

        public int Rows { get; private set; }

        /// <summary>
        /// The file's size so far, give or take the last thousand rows or so, which may still be in the compressor.
        /// </summary>
        public long Size => _rows.Size + _strings.Size;

        /// <param name="number">The mobile number as Tata Tele wants it: 12 digits, starting with 91.</param>
        /// <param name="values">The values for $1, $2, ... in order.</param>
        public void AddRow(string number, IReadOnlyList<string> values)
        {
            if (number.Length != 12 || !number.All(char.IsAsciiDigit))
            {
                throw new ArgumentException("The number must be 12 digits.", nameof(number));
            }

            Rows++;
            string row = Rows.ToString(CultureInfo.InvariantCulture);
            _rows.Text.Write($"<row r=\"{row}\"><c r=\"A{row}\" s=\"1\"><v>{number}</v></c>");
            for (int i = 0; i < values.Count; i++)
            {
                _strings.Text.Write($"<si><t xml:space=\"preserve\">{Escape(values[i])}</t></si>");
                _rows.Text.Write($"<c r=\"{ColumnName(i + 1)}{row}\" t=\"s\"><v>{_stringCount.ToString(CultureInfo.InvariantCulture)}</v></c>");
                _stringCount++;
            }

            _rows.Text.Write("</row>");
        }

        /// <summary>The finished workbook. Nothing can be added afterwards.</summary>
        public byte[] Finish()
        {
            using var file = new MemoryStream();
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            {
                Add(zip, "[Content_Types].xml", Header +
                    """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/><Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/></Types>""");
                Add(zip, "_rels/.rels", Header +
                    """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
                Add(zip, "xl/workbook.xml", Header +
                    """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="Sample" sheetId="1" r:id="rId1"/></sheets></workbook>""");
                Add(zip, "xl/_rels/workbook.xml.rels", Header +
                    """<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/><Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/sharedStrings" Target="sharedStrings.xml"/></Relationships>""");
                // Style 1 (number format "0") shows the 12-digit number in full instead of 9.19E+11.
                Add(zip, "xl/styles.xml", Header +
                    """<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="1"><font><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="1" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs></styleSheet>""");
                _strings.CopyInto(zip, "xl/sharedStrings.xml",
                    $"{Header}<sst xmlns=\"{MainNs}\" count=\"{_stringCount}\" uniqueCount=\"{_stringCount}\">", "</sst>");
                _rows.CopyInto(zip, "xl/worksheets/sheet1.xml",
                    $"{Header}<worksheet xmlns=\"{MainNs}\"><sheetData>", "</sheetData></worksheet>");
            }

            return file.ToArray();
        }

        public void Dispose()
        {
            _rows.Dispose();
            _strings.Dispose();
        }

        /// <summary>0 = A, 1 = B, ... 26 = AA.</summary>
        public static string ColumnName(int index)
        {
            string name = string.Empty;
            for (int i = index; i >= 0; i = i / 26 - 1)
            {
                name = (char)('A' + i % 26) + name;
            }

            return name;
        }

        /// <summary>XML text, without the control characters XML does not allow (they would make the file unreadable).</summary>
        private static string Escape(string value)
        {
            var clean = new StringBuilder(value.Length);
            foreach (Rune rune in value.EnumerateRunes())
            {
                int v = rune.Value;
                switch (v)
                {
                    case '&': clean.Append("&amp;"); break;
                    case '<': clean.Append("&lt;"); break;
                    case '>': clean.Append("&gt;"); break;
                    default:
                        if ((v >= 0x20 || v is '\t' or '\n' or '\r') && v is not (0xFFFE or 0xFFFF))
                        {
                            clean.Append(rune.ToString());
                        }

                        break;
                }
            }

            return clean.ToString();
        }

        private static void Add(ZipArchive zip, string name, string content)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name, CompressionLevel.Optimal).Open(), Utf8);
            writer.Write(content);
        }

        /// <summary>Text kept compressed in memory while it grows.</summary>
        private sealed class Part : IDisposable
        {
            private readonly MemoryStream _buffer = new();

            public Part()
            {
                Text = new StreamWriter(new DeflateStream(_buffer, CompressionLevel.Optimal, leaveOpen: true), Utf8, 16 * 1024);
            }

            public StreamWriter Text { get; }

            public long Size => _buffer.Length;

            public void CopyInto(ZipArchive zip, string name, string before, string after)
            {
                Text.Dispose();
                _buffer.Position = 0;
                using Stream entry = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
                entry.Write(Utf8.GetBytes(before));
                using (var read = new DeflateStream(_buffer, CompressionMode.Decompress, leaveOpen: true))
                {
                    read.CopyTo(entry);
                }

                entry.Write(Utf8.GetBytes(after));
            }

            public void Dispose()
            {
                Text.Dispose();
                _buffer.Dispose();
            }
        }
    }
}
