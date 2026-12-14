using Microsoft.Data.SqlClient;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Runs the NSDC candidate sync: every half minute it looks for a "Sync now" request, or starts the scheduled run when
    /// it is due (NsdcApi:ScheduleMonths, ScheduleDay, ScheduleAtIst; Indian time), and works through it to the end.
    /// One run at a time. Needs "Always On" on the App Service, or an idle app sleeps and the sync waits until someone
    /// opens the app.
    /// </summary>
    public sealed class NsdcSyncWorker : BackgroundService
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

        private readonly IServiceScopeFactory _scopes;
        private readonly ILogger<NsdcSyncWorker> _logger;

        public NsdcSyncWorker(IServiceScopeFactory scopes, ILogger<NsdcSyncWorker> logger)
        {
            _scopes = scopes;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            DateTime quietUntil = DateTime.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                if (DateTime.UtcNow < quietUntil)
                {
                    continue;
                }

                try
                {
                    await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
                    INsdcSyncService sync = scope.ServiceProvider.GetRequiredService<INsdcSyncService>();
                    if (await sync.ClaimNextAsync(stoppingToken) is int runId)
                    {
                        await sync.ProcessAsync(runId, stoppingToken);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (SqlException ex) when (ex.Number == 208)
                {
                    // Invalid object name: the tables are not there yet.
                    _logger.LogWarning("The NSDC sync is waiting for its tables (run Scripts/2026-12-11_NsdcCandidates.sql).");
                    quietUntil = DateTime.UtcNow.AddMinutes(10);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "The NSDC sync worker hit an error; trying again shortly.");
                    quietUntil = DateTime.UtcNow.AddMinutes(1);
                }
            }
        }
    }
}
