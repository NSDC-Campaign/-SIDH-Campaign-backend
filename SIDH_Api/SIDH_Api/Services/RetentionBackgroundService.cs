using Microsoft.Extensions.Options;
using SIDH_Api.DTOs.Retention;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// The scheduled purge: once a day at Retention__Schedule__HourUtc, when Retention__Enabled and
    /// Retention__Schedule__Enabled are both true. Both are off by default, so deploying this changes nothing.
    ///
    /// A run deletes at most MaxRowsPerRun rows per data set, oldest first, so a first run on a large backlog
    /// works through it over several days instead of in one long transaction. Every run that deletes anything is
    /// written to the deletion log. If two instances run at once nothing is lost: deleting a row twice is harmless.
    /// </summary>
    public sealed class RetentionBackgroundService : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly RetentionSettings _settings;
        private readonly ILogger<RetentionBackgroundService> _logger;
        private readonly TimeProvider _clock;

        public RetentionBackgroundService(
            IServiceScopeFactory scopes,
            IOptions<RetentionSettings> settings,
            ILogger<RetentionBackgroundService> logger,
            TimeProvider? clock = null)
        {
            _scopes = scopes;
            _settings = settings.Value;
            _logger = logger;
            _clock = clock ?? TimeProvider.System;
        }

        /// <summary>The next occurrence of <paramref name="hourUtc"/> strictly after <paramref name="now"/>.</summary>
        public static DateTime NextRun(DateTime now, int hourUtc)
        {
            int hour = Math.Clamp(hourUtc, 0, 23);
            DateTime today = new(now.Year, now.Month, now.Day, hour, 0, 0, DateTimeKind.Utc);
            return today > now ? today : today.AddDays(1);
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_settings.Enabled || !_settings.Schedule.Enabled)
            {
                _logger.LogInformation("Scheduled retention purge is off (Retention__Enabled and Retention__Schedule__Enabled).");
                return;
            }

            _logger.LogInformation("Scheduled retention purge is on: daily at {Hour:00}:00 UTC.", _settings.Schedule.HourUtc);

            while (!stoppingToken.IsCancellationRequested)
            {
                DateTime now = _clock.GetUtcNow().UtcDateTime;
                try
                {
                    await Task.Delay(NextRun(now, _settings.Schedule.HourUtc) - now, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    using IServiceScope scope = _scopes.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<IDataRetentionService>();
                    PurgeReport report = await service.RunPurgeAsync(apply: true, userId: null, stoppingToken);

                    _logger.LogInformation(
                        "Scheduled retention purge finished: {Deleted} row(s) deleted, {Held} held by legal hold.",
                        report.DataSets.Sum(s => s.Deleted), report.DataSets.Sum(s => s.Held));
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // A failed run must not stop tomorrow's.
                    _logger.LogError(ex, "Scheduled retention purge failed.");
                }
            }
        }
    }
}
