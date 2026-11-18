using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace SIDH_Api.Integrations.Smartflo
{
    /// <summary>One dialer campaign from the Smartflo portal: only its ID and name (the agent and group IDs Smartflo also sends are dropped).</summary>
    public sealed record DialerCampaignOption(string Id, string Name);

    /// <summary>
    /// The dialer campaigns to choose from in the campaign form. <see cref="Available"/> is false when Smartflo is not set up
    /// or did not answer; the form then falls back to typing the ID, and <see cref="Reason"/> says why.
    /// </summary>
    public sealed record DialerCampaignList(bool Available, string? Reason, IReadOnlyList<DialerCampaignOption> Campaigns);

    public interface IDialerCampaignDirectory
    {
        Task<DialerCampaignList> ListAsync(bool refresh, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Lists the dialer campaigns created in the Smartflo portal (GET /v1/dialer/campaign), so the operator picks one instead
    /// of copying its ID by hand. A successful answer is kept for a few minutes: the list changes only when someone creates a
    /// campaign in the portal, and Smartflo's request rate is shared with the lead pushes. Failures are not kept.
    /// </summary>
    public sealed class SmartfloDialerCampaigns : IDialerCampaignDirectory
    {
        private const string CacheKey = "smartflo:dialer-campaigns";
        private static readonly TimeSpan CacheFor = TimeSpan.FromMinutes(5);

        private readonly SmartfloApi _api;
        private readonly SmartfloSettings _settings;
        private readonly IMemoryCache _cache;
        private readonly ILogger<SmartfloDialerCampaigns> _logger;

        public SmartfloDialerCampaigns(SmartfloApi api, IOptions<SmartfloSettings> settings, IMemoryCache cache, ILogger<SmartfloDialerCampaigns> logger)
        {
            _api = api;
            _settings = settings.Value;
            _cache = cache;
            _logger = logger;
        }

        public async Task<DialerCampaignList> ListAsync(bool refresh, CancellationToken cancellationToken)
        {
            if (!_api.IsConfigured)
            {
                return new DialerCampaignList(false, "Smartflo is not set up on the server.", Array.Empty<DialerCampaignOption>());
            }

            if (!refresh && _cache.TryGetValue(CacheKey, out DialerCampaignList? cached) && cached is not null)
            {
                return cached;
            }

            SmartfloResponse response;
            try
            {
                response = await _api.SendAsync(HttpMethod.Get, _settings.DialerCampaignsPath, null, cancellationToken);
            }
            catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException
                                       || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                _logger.LogWarning(ex, "Could not list Smartflo dialer campaigns.");
                return new DialerCampaignList(false, "Smartflo did not answer.", Array.Empty<DialerCampaignOption>());
            }

            if (!response.Succeeded)
            {
                string why = response.Describe();
                _logger.LogWarning("Smartflo refused the dialer campaign list: {Reason}", why);
                return new DialerCampaignList(false, "Smartflo refused the request (" + why + ").", Array.Empty<DialerCampaignOption>());
            }

            var list = new DialerCampaignList(true, null, Parse(response.Body));
            _cache.Set(CacheKey, list, CacheFor);
            return list;
        }

        /// <summary>Reads {"data":[{"id":…,"name":…}]} and the likely variants (a bare array, campaign_id / campaign_name).</summary>
        public static IReadOnlyList<DialerCampaignOption> Parse(string? body)
        {
            using JsonDocument? doc = SmartfloJson.TryParse(body);
            if (doc is null)
            {
                return Array.Empty<DialerCampaignOption>();
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var campaigns = new List<DialerCampaignOption>();

            foreach (JsonElement item in SmartfloJson.Items(doc.RootElement))
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                string? id = SmartfloJson.FirstString(item, "id", "campaign_id");
                if (string.IsNullOrWhiteSpace(id) || !seen.Add(id))
                {
                    continue;
                }

                string? name = SmartfloJson.FirstString(item, "name", "campaign_name");
                campaigns.Add(new DialerCampaignOption(id, string.IsNullOrWhiteSpace(name) ? "Campaign " + id : name.Trim()));
            }

            return campaigns.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
