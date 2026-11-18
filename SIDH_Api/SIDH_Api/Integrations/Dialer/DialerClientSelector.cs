using Microsoft.Extensions.Options;
using SIDH_Api.Integrations.Smartflo;

namespace SIDH_Api.Integrations.Dialer
{
    /// <summary>Hands out the dialer named in <c>Dialer:Provider</c>.</summary>
    public static class DialerClientSelector
    {
        public static IDialerClient Select(IServiceProvider services)
        {
            DialerSettings settings = services.GetRequiredService<IOptions<DialerSettings>>().Value;

            return settings.UsesSmartflo
                ? services.GetRequiredService<SmartfloDialerClient>()
                : services.GetRequiredService<OzonetelDialerClient>();
        }
    }
}
