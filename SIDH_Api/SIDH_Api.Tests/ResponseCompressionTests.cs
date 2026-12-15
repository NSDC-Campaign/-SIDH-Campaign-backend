using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Which responses are compressed: JSON in general, never those that carry a secret.</summary>
    public class ResponseCompressionTests
    {
        [Theory]
        [InlineData("/api/campaigns/5/recipients", true)]
        [InlineData("/api/nsdc-sync/status", true)]
        [InlineData("/api/analytics", true)]
        [InlineData("/api/forms/12/responses", true)]
        [InlineData("/api/auth/login", false)]
        [InlineData("/api/auth/refresh-token", false)]
        [InlineData("/API/Auth/mfa/challenge/verify", false)]
        [InlineData("/api/forms/token/abc", false)]
        [InlineData("/api/track/form-submitted/abc", false)]
        [InlineData("/api/webhooks/tata/sms", false)]
        [InlineData("/api/authors", true)] // a path that only starts with the same letters is not excluded
        public void Responses_that_carry_secrets_are_never_compressed(string path, bool compressed)
        {
            Assert.Equal(compressed, ResponseCompressionSetup.ShouldCompress(new PathString(path)));
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData("true", true)]
        [InlineData("false", false)]
        public void Compression_is_on_unless_switched_off(string? value, bool enabled)
        {
            var settings = new Dictionary<string, string?>();
            if (value is not null)
            {
                settings["ResponseCompression:Enabled"] = value;
            }

            IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            Assert.Equal(enabled, ResponseCompressionSetup.IsEnabled(configuration));
        }
    }
}
