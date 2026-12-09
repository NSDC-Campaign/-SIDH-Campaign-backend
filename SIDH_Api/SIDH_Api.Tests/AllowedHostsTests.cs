using System.Text.Json;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>
    /// Keeps host filtering from being quietly switched back off in the file that ships to
    /// production. Development is deliberately open (tunnels change names), so only the base file is held to this.
    /// </summary>
    public class AllowedHostsTests
    {
        private static string BaseSettingsPath()
        {
            string? dir = AppContext.BaseDirectory;
            while (dir is not null && !File.Exists(Path.Combine(dir, "SIDH_Api", "appsettings.json")))
            {
                dir = Path.GetDirectoryName(dir);
            }

            Assert.NotNull(dir);
            return Path.Combine(dir!, "SIDH_Api", "appsettings.json");
        }

        private static string AllowedHosts()
        {
            using JsonDocument doc = JsonDocument.Parse(
                File.ReadAllText(BaseSettingsPath()),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            return doc.RootElement.GetProperty("AllowedHosts").GetString() ?? string.Empty;
        }

        [Fact]
        public void The_shipped_settings_do_not_accept_any_host()
        {
            string[] hosts = AllowedHosts().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            Assert.NotEmpty(hosts);
            Assert.DoesNotContain("*", hosts);
            Assert.DoesNotContain(hosts, h => h.StartsWith("*.", StringComparison.Ordinal) && h.Length <= 3);
        }

        [Fact]
        public void The_live_api_host_is_allowed_and_the_spa_origin_is_not_mistaken_for_a_host()
        {
            string[] hosts = AllowedHosts().Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            Assert.Contains("nsdc-campaign-crm-backend-arb6bpfhfuheg7ff.centralindia-01.azurewebsites.net", hosts);
            Assert.DoesNotContain(hosts, h => h.Contains("azurestaticapps.net", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(hosts, h => h.Contains("://", StringComparison.Ordinal));   // a host name, not a URL
        }
    }
}
