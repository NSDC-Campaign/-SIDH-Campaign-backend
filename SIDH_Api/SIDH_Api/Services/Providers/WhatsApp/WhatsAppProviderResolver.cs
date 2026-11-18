using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.WhatsApp
{
    public class WhatsAppProviderResolver : IWhatsAppProviderResolver
    {
        private const string WhatsAppProviderType = "WhatsApp";

        private readonly SidhContext _db;
        private readonly IEnumerable<IWhatsAppProvider> _providers;
        private readonly WhatsAppGatewaySettings _gateway;
        private readonly IProviderSecretProtector _secrets;
        private readonly ILogger<WhatsAppProviderResolver> _logger;

        public WhatsAppProviderResolver(
            SidhContext db,
            IEnumerable<IWhatsAppProvider> providers,
            IOptions<WhatsAppGatewaySettings> gateway,
            IProviderSecretProtector secrets,
            ILogger<WhatsAppProviderResolver> logger)
        {
            _db = db;
            _providers = providers;
            _gateway = gateway.Value;
            _secrets = secrets;
            _logger = logger;
        }

        public async Task<ResolvedWhatsAppProvider> ResolveAsync(
            int? providerId = null,
            CancellationToken cancellationToken = default)
        {
            IQueryable<CommunicationProvider> query = _db.CommunicationProviders.AsNoTracking()
                .Where(p => p.ProviderType == WhatsAppProviderType && p.IsActive);

            query = providerId is int id
                ? query.Where(p => p.ProviderId == id)
                : query.OrderByDescending(p => p.ProviderId);

            // Credentials are stored encrypted; hand the provider the usable values.
            CommunicationProvider? configuration =
                (await query.FirstOrDefaultAsync(cancellationToken)).WithRevealedSecrets(_secrets, _logger);

            IWhatsAppProvider provider = ResolveByName(configuration?.ProviderName);
            return new ResolvedWhatsAppProvider(provider, configuration);
        }

        private IWhatsAppProvider ResolveByName(string? providerName)
        {
            if (!string.IsNullOrWhiteSpace(providerName))
            {
                IWhatsAppProvider? match = _providers.FirstOrDefault(p =>
                    string.Equals(p.Name, providerName, StringComparison.OrdinalIgnoreCase));

                if (match is not null)
                {
                    return match;
                }

                _logger.LogWarning(
                    "No IWhatsAppProvider registered for '{ProviderName}'; falling back to the configured gateway.",
                    providerName);
            }

            // No DB provider selected: use the configured gateway (e.g. "Meta"),
            // then the built-in default simulator, then whatever is registered.
            return _providers.FirstOrDefault(p => string.Equals(p.Name, _gateway.Provider, StringComparison.OrdinalIgnoreCase))
                   ?? _providers.FirstOrDefault(p => p.Name == DefaultWhatsAppProvider.ProviderName)
                   ?? _providers.First();
        }
    }
}
