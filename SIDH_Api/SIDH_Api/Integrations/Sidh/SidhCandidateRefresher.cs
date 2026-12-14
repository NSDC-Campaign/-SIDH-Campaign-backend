using Microsoft.Extensions.Options;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Integrations.Sidh
{
    /// <summary>
    /// Keeps the SIDH candidate list warm: reads it shortly after the API starts, then again before the held copy runs
    /// out (at 80% of Sidh:CacheSeconds). Requests keep using the current copy while a refresh runs, so after start-up
    /// nobody waits for the full read (2.6 lakh candidates were 520 requests and about 30 seconds from a developer
    /// machine). A failed refresh is logged and retried a minute later; the current copy stays in use until it expires.
    /// </summary>
    public sealed class SidhCandidateRefresher : BackgroundService
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly SidhSettings _settings;
        private readonly ILogger<SidhCandidateRefresher> _logger;

        public SidhCandidateRefresher(IServiceScopeFactory scopes, IOptions<SidhSettings> settings, ILogger<SidhCandidateRefresher> logger)
        {
            _scopes = scopes;
            _settings = settings.Value;
            _logger = logger;
        }

        /// <summary>
        /// How long after a successful read the next one starts: 80% of the cache time, which is never below
        /// <see cref="SidhSettings.MinimumCacheSeconds"/>, so reads are at least 4 minutes apart.
        /// </summary>
        public static TimeSpan IntervalFor(int cacheSeconds) =>
            TimeSpan.FromSeconds((int)(Math.Max(cacheSeconds, SidhSettings.MinimumCacheSeconds) * 0.8));

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!_settings.BackgroundRefresh || _settings.CacheSeconds <= 0
                || (!_settings.UsesDatabase && !_settings.UsesNsdc && string.IsNullOrWhiteSpace(_settings.BaseUrl)))
            {
                return;
            }

            if (_settings.CacheSeconds < SidhSettings.MinimumCacheSeconds)
            {
                _logger.LogWarning("Sidh:CacheSeconds is {Configured}; using {Used} seconds, the minimum for the candidate list.",
                    _settings.CacheSeconds, _settings.EffectiveCacheSeconds);
            }

            TimeSpan interval = IntervalFor(_settings.EffectiveCacheSeconds);
            TimeSpan wait = TimeSpan.FromSeconds(5);   // let the API finish starting first

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(wait, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }

                try
                {
                    using IServiceScope scope = _scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<ISidhCandidateService>().RefreshAsync(stoppingToken);
                    wait = interval;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Background refresh of the SIDH candidate list failed; trying again in a minute.");
                    wait = TimeSpan.FromMinutes(1);
                }
            }
        }
    }
}
