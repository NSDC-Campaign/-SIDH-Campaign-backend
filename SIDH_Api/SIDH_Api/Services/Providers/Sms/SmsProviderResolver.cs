using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.Sms
{
    public class SmsProviderResolver : ISmsProviderResolver
    {
        private const string SmsProviderType = "SMS";

        private readonly SidhContext _db;
        private readonly IEnumerable<ISmsProvider> _providers;
        private readonly SmsGatewaySettings _gateway;
        private readonly IProviderSecretProtector _secrets;
        private readonly ILogger<SmsProviderResolver> _logger;

        public SmsProviderResolver(
            SidhContext db,
            IEnumerable<ISmsProvider> providers,
            IOptions<SmsGatewaySettings> gateway,
            IProviderSecretProtector secrets,
            ILogger<SmsProviderResolver> logger)
        {
            _db = db;
            _providers = providers;
            _gateway = gateway.Value;
            _secrets = secrets;
            _logger = logger;
        }

        public async Task<ResolvedSmsProvider> ResolveAsync(
            int? providerId = null,
            CancellationToken cancellationToken = default)
        {
            IQueryable<CommunicationProvider> query = _db.CommunicationProviders.AsNoTracking()
                .Where(p => p.ProviderType == SmsProviderType && p.IsActive);

            query = providerId is int id
                ? query.Where(p => p.ProviderId == id)
                : query.OrderByDescending(p => p.ProviderId);

            // Credentials are stored encrypted; hand the provider the usable values.
            CommunicationProvider? configuration =
                (await query.FirstOrDefaultAsync(cancellationToken)).WithRevealedSecrets(_secrets, _logger);

            ISmsProvider provider = ResolveByName(configuration?.ProviderName);
            return new ResolvedSmsProvider(provider, configuration);
        }

        private ISmsProvider ResolveByName(string? providerName)
        {
            if (!string.IsNullOrWhiteSpace(providerName))
            {
                ISmsProvider? match = _providers.FirstOrDefault(p =>
                    string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));

                if (match is not null)
                {
                    return match;
                }

                _logger.LogWarning(
                    "No ISmsProvider registered for '{ProviderName}'; falling back to the configured gateway.",
                    providerName);
            }

            // No DB provider selected: use the configured gateway (e.g. "TataBulk"),
            // then the built-in default simulator, then whatever is registered.
            return _providers.FirstOrDefault(p => string.Equals(p.Name, _gateway.Provider, StringComparison.OrdinalIgnoreCase))
                   ?? _providers.FirstOrDefault(p => p.Name == DefaultSmsProvider.ProviderName)
                   ?? _providers.First();
        }
    }
}
