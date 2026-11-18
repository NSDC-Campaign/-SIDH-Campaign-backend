using Microsoft.EntityFrameworkCore;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.Ivrs
{
    public class IvrsProviderResolver : IIvrsProviderResolver
    {
        private const string IvrsProviderType = "IVRS";

        private readonly SidhContext _db;
        private readonly IEnumerable<IIvrsProvider> _providers;
        private readonly IProviderSecretProtector _secrets;
        private readonly ILogger<IvrsProviderResolver> _logger;

        public IvrsProviderResolver(
            SidhContext db,
            IEnumerable<IIvrsProvider> providers,
            IProviderSecretProtector secrets,
            ILogger<IvrsProviderResolver> logger)
        {
            _db = db;
            _providers = providers;
            _secrets = secrets;
            _logger = logger;
        }

        public async Task<ResolvedIvrsProvider> ResolveAsync(
            int? providerId = null,
            CancellationToken cancellationToken = default)
        {
            IQueryable<CommunicationProvider> query = _db.CommunicationProviders.AsNoTracking()
                .Where(p => p.ProviderType == IvrsProviderType && p.IsActive);

            query = providerId is int id
                ? query.Where(p => p.ProviderId == id)
                : query.OrderByDescending(p => p.ProviderId);

            // Credentials are stored encrypted; hand the provider the usable values.
            CommunicationProvider? configuration =
                (await query.FirstOrDefaultAsync(cancellationToken)).WithRevealedSecrets(_secrets, _logger);

            IIvrsProvider provider = ResolveByName(configuration?.ProviderName);
            return new ResolvedIvrsProvider(provider, configuration);
        }

        private IIvrsProvider ResolveByName(string? providerName)
        {
            if (!string.IsNullOrWhiteSpace(providerName))
            {
                IIvrsProvider? match = _providers.FirstOrDefault(p =>
                    string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));

                if (match is not null)
                {
                    return match;
                }

                _logger.LogWarning(
                    "No IIvrsProvider registered for '{ProviderName}'; falling back to the default provider.",
                    providerName);
            }

            return _providers.FirstOrDefault(p => p.Name == DefaultIvrsProvider.ProviderName)
                   ?? _providers.First();
        }
    }
}
