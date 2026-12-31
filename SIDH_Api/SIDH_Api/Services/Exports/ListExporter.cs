using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.Options;
using SIDH_Api.DTOs;

namespace SIDH_Api.Services.Exports
{
    /// <summary>Settings for the Excel downloads (the "Export" section; Export__MaxRows as an App Service setting).</summary>
    public sealed class ExportSettings
    {
        /// <summary>The most rows one file may have. Excel itself stops at 10,48,575 below the heading.</summary>
        public int MaxRows { get; set; } = 1_000_000;

        public int Limit => Math.Clamp(MaxRows, 1, ExcelWriter.MaxRows);
    }

    /// <summary>A list ready to be written as an Excel file. Building it reads no more than a count.</summary>
    public sealed class ExportPlan
    {
        /// <summary>The heading of the second sheet, e.g. "Skipped candidates".</summary>
        public required string Title { get; init; }

        /// <summary>The name of the first sheet.</summary>
        public required string SheetName { get; init; }

        /// <summary>Without the date and ".xlsx", e.g. "form-responses".</summary>
        public required string FileName { get; init; }

        public required IReadOnlyList<ExcelColumn> Columns { get; init; }

        /// <summary>The filters in force, in words, for the second sheet.</summary>
        public required IReadOnlyList<(string Name, string Value)> Filters { get; init; }

        /// <summary>Anything a reader of the file should know, e.g. that states could not be looked up.</summary>
        public string? Note { get; init; }

        /// <summary>How many rows match. Counting may stop just past the limit.</summary>
        public required int RowCount { get; init; }

        /// <summary>The rows, a slice at a time, each with one value per column (see <see cref="ExcelWriter"/> for the types).</summary>
        public required Func<CancellationToken, IAsyncEnumerable<IReadOnlyList<object?[]>>> ReadSlices { get; init; }
    }

    public interface IListExporter
    {
        /// <summary>The most rows one file may have.</summary>
        int MaxRows { get; }

        /// <summary>
        /// Sends the list as an Excel file while it is being read; nothing is kept on the server. A failure result means
        /// nothing was sent yet, so it can be answered as usual. <paramref name="audit"/> records the download, with
        /// counts and never with what was filtered on.
        /// </summary>
        Task<ServiceResult<int>> SendAsync(ExportPlan plan, HttpResponse response, Func<string, Task> audit, CancellationToken cancellationToken);
    }

    /// <summary>Singleton: it lets one large export through at a time, as the database is small.</summary>
    public sealed class ListExporter : IListExporter
    {
        /// <summary>Exports longer than this wait for each other (the website warns from the same number).</summary>
        public const int LargeRows = 200_000;

        private readonly IOptionsMonitor<ExportSettings> _settings;
        private readonly ILogger<ListExporter> _logger;
        private readonly SemaphoreSlim _large = new(1, 1);

        public ListExporter(IOptionsMonitor<ExportSettings> settings, ILogger<ListExporter> logger)
        {
            _settings = settings;
            _logger = logger;
        }

        public int MaxRows => _settings.CurrentValue.Limit;

        public async Task<ServiceResult<int>> SendAsync(
            ExportPlan plan, HttpResponse response, Func<string, Task> audit, CancellationToken cancellationToken)
        {
            if (plan.RowCount == 0)
            {
                return ServiceResult<int>.Fail("There is nothing to export for these filters.");
            }

            if (plan.RowCount > MaxRows)
            {
                return ServiceResult<int>.Fail(
                    $"This list has more than {InLakhs(MaxRows)} rows, the most one file can have. Narrow the filters and export it in parts.");
            }

            bool large = plan.RowCount > LargeRows;
            if (large && !await _large.WaitAsync(0, cancellationToken))
            {
                return ServiceResult<int>.Fail(
                    "Another large export is running. Please try again in a few minutes.", StatusCodes.Status409Conflict);
            }

            try
            {
                return ServiceResult<int>.Ok(await WriteAsync(plan, response, audit, cancellationToken));
            }
            catch when (response.HasStarted)
            {
                // Half a file must not look like a whole one: cut the connection, so the browser reports a failed download.
                response.HttpContext.Abort();
                throw;
            }
            finally
            {
                if (large)
                {
                    _large.Release();
                }
            }
        }

        private async Task<int> WriteAsync(ExportPlan plan, HttpResponse response, Func<string, Task> audit, CancellationToken cancellationToken)
        {
            var clock = Stopwatch.StartNew();
            DateTime now = DateTime.UtcNow;

            // Recorded before the first row leaves, so a download cut short is on record too.
            await audit($"started; {plan.RowCount} row(s) expected");

            response.ContentType = ExcelWriter.ContentType;
            response.Headers.ContentDisposition =
                $"attachment; filename=\"{plan.FileName}-{now.AddMinutes(330).ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.xlsx\"";

            await using ExcelWriter excel = await ExcelWriter.StartAsync(response.Body, plan.SheetName, plan.Columns, cancellationToken);
            await foreach (IReadOnlyList<object?[]> slice in plan.ReadSlices(cancellationToken))
            {
                foreach (object?[] row in slice)
                {
                    await excel.AddRowAsync(row, cancellationToken);
                }

                await excel.FlushAsync(cancellationToken);
            }

            var about = new List<(string, object?)> { ("Exported on", now), ("Rows", excel.Rows) };
            about.AddRange(plan.Filters.Select(f => ("Filter: " + f.Name, (object?)f.Value)));
            if (plan.Filters.Count == 0)
            {
                about.Add(("Filters", "None, the whole list"));
            }

            about.Add(("Dates and times", "Indian time (IST)"));
            if (plan.Note is not null)
            {
                about.Add(("Please note", plan.Note));
            }

            await excel.FinishAsync(plan.Title, about, cancellationToken);

            await audit($"{excel.Rows} row(s)");
            _logger.LogInformation("Exported {Rows} row(s) of {List} in {Seconds:0.0} s.", excel.Rows, plan.FileName, clock.Elapsed.TotalSeconds);
            return excel.Rows;
        }

        /// <summary>"10 lakh", "2.5 lakh"; plain figures below one lakh.</summary>
        private static string InLakhs(int rows) => rows >= 100_000
            ? (rows / 100_000d).ToString("0.##", CultureInfo.InvariantCulture) + " lakh"
            : rows.ToString("N0", CultureInfo.InvariantCulture);
    }
}
