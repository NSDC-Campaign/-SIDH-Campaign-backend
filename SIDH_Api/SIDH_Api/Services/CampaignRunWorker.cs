using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// Works through background sends (CampaignRuns): every few seconds it takes a running run that no server holds
    /// and sends it to the end, a few runs side by side. After a restart it simply picks the runs up again; each carries
    /// on from where it stopped. Needs "Always On" on the App Service, or an idle app sleeps and sending waits.
    /// </summary>
    public sealed class CampaignRunWorker : BackgroundService
    {
        /// <summary>Runs one server sends side by side (each with its own MaxPerSecond).</summary>
        private const int MaxConcurrentRuns = 2;

        private readonly IServiceScopeFactory _scopes;
        private readonly CampaignRunSettings _settings;
        private readonly ILogger<CampaignRunWorker> _logger;
        private readonly string _owner = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid().ToString("N")[..8]}";
        private readonly Dictionary<int, Task> _active = new();

        public CampaignRunWorker(IServiceScopeFactory scopes, IOptions<CampaignRunSettings> settings, ILogger<CampaignRunWorker> logger)
        {
            _scopes = scopes;
            _settings = settings.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_settings.Enabled)
            {
                _logger.LogWarning("Background sending is off (CampaignRuns:Enabled is false): started sends wait until it is on.");
                return;
            }

            DateTime quietUntil = DateTime.MinValue;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_settings.PollInterval, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                foreach (int done in _active.Where(a => a.Value.IsCompleted).Select(a => a.Key).ToList())
                {
                    _active.Remove(done);
                }

                if (DateTime.UtcNow < quietUntil)
                {
                    continue;
                }

                try
                {
                    while (_active.Count < MaxConcurrentRuns)
                    {
                        int? runId;
                        using (IServiceScope scope = _scopes.CreateScope())
                        {
                            runId = await scope.ServiceProvider.GetRequiredService<ICampaignRunService>()
                                .ClaimNextAsync(_owner, _active.Keys.ToList(), stoppingToken);
                        }

                        if (runId is not int id)
                        {
                            break;
                        }

                        _logger.LogInformation("Sending run {RunId} on {Owner}.", id, _owner);
                        _active[id] = Task.Run(() => ProcessAsync(id, stoppingToken), CancellationToken.None);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (SqlException ex) when (ex.Number == 208)
                {
                    // Invalid object name: Scripts/2026-12-09_CampaignRuns.sql has not been run yet.
                    _logger.LogWarning("Background sending is waiting for the CampaignRuns table (run Scripts/2026-12-09_CampaignRuns.sql).");
                    quietUntil = DateTime.UtcNow.AddMinutes(10);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Looking for campaign runs to send failed; trying again shortly.");
                    quietUntil = DateTime.UtcNow.AddMinutes(1);
                }
            }

            // Let the runs in hand finish their current batch and hand back their lease.
            await Task.WhenAll(_active.Values);
        }

        private async Task ProcessAsync(int runId, CancellationToken stoppingToken)
        {
            try
            {
                await using AsyncServiceScope scope = _scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<ICampaignRunService>().ProcessAsync(runId, _owner, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Run {RunId} stopped with an error.", runId);
            }
        }
    }
}
