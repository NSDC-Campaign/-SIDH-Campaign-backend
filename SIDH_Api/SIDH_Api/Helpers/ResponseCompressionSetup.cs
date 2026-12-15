using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Compresses the API's JSON responses (Brotli, or Gzip for older clients) so lists and reports reach the browser
    /// faster on slow connections. Browsers, Swagger and Postman unzip on their own, so the data looks the same when
    /// debugging. Switched by the setting ResponseCompression:Enabled (on by default).
    /// <para>
    /// Responses that carry a secret (sign-in, token refresh, password and two-step verification, form links and
    /// tracking tokens) are never compressed. Compressing a secret next to text a visitor can influence lets an attacker
    /// guess it from the response size over HTTPS (the "BREACH" attack). Those responses are small, so nothing is lost.
    /// Webhooks are left as they are too: the providers' calls do not need it.
    /// </para>
    /// </summary>
    public static class ResponseCompressionSetup
    {
        /// <summary>Path starts that are never compressed.</summary>
        public static readonly string[] ExcludedPaths =
        {
            "/api/auth",
            "/api/forms/token",
            "/api/track",
            "/api/webhooks",
        };

        public static bool IsEnabled(IConfiguration configuration) =>
            configuration.GetValue("ResponseCompression:Enabled", true);

        /// <summary>True when a response to this path may be compressed.</summary>
        public static bool ShouldCompress(PathString path) =>
            !ExcludedPaths.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase));

        public static IServiceCollection AddSidhResponseCompression(this IServiceCollection services, IConfiguration configuration)
        {
            if (!IsEnabled(configuration))
            {
                return services;
            }

            services.AddResponseCompression(options =>
            {
                options.EnableForHttps = true;
                options.Providers.Add<BrotliCompressionProvider>();
                options.Providers.Add<GzipCompressionProvider>();
                options.MimeTypes = new[] { "application/json", "application/problem+json" };
            });

            // Measured on 1,000 recipient-like rows (167 KB): Brotli "Fastest" gives 25 KB in under 1 ms; Gzip (older
            // clients only) needs "Optimal" to get close (23 KB, about 1 ms; "Fastest" leaves 35 KB).
            services.Configure<BrotliCompressionProviderOptions>(o => o.Level = CompressionLevel.Fastest);
            services.Configure<GzipCompressionProviderOptions>(o => o.Level = CompressionLevel.Optimal);
            return services;
        }

        public static IApplicationBuilder UseSidhResponseCompression(this IApplicationBuilder app, IConfiguration configuration)
        {
            if (!IsEnabled(configuration))
            {
                return app;
            }

            return app.UseWhen(context => ShouldCompress(context.Request.Path), branch => branch.UseResponseCompression());
        }
    }
}
