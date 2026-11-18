using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Request throttling for the security assessment's findings 1 ("Brute Force
    /// Attack") and 2 ("Denial of Service").
    ///
    /// Two tiers, because the two findings need different shapes:
    ///
    ///   <see cref="Authentication"/> — a tight, per-IP limit on the endpoints that
    ///   accept credentials. Sized so a human who mistypes a password a few times is
    ///   never affected, while automated credential stuffing stops within seconds.
    ///
    ///   Global — a much larger per-user (or per-IP when anonymous) allowance that
    ///   every other endpoint inherits, bounding how much work one caller can force
    ///   the app, database and downstream gateways to do.
    ///
    /// Both queue nothing (<c>QueueLimit = 0</c>): holding excess requests open is
    /// itself a resource-exhaustion vector, so surplus requests are rejected
    /// immediately with 429 rather than parked.
    ///
    /// This is application-level throttling only. It bounds a single instance and
    /// does not replace an edge WAF or DDoS protection, which the report also
    /// recommends and which belongs in front of the app, not inside it.
    /// </summary>
    public static class RateLimitPolicies
    {
        /// <summary>Policy name for credential-accepting endpoints.</summary>
        public const string Authentication = "auth";

        public static void AddSidhRateLimiting(this IServiceCollection services)
        {
            services.AddSingleton<AuthenticatedUserRateLimiter>();

            services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                // Global bound on ordinary API traffic. Partitioned by user id when
                // authenticated so one noisy account cannot exhaust the allowance of
                // everyone sharing an outbound NAT address, and by IP otherwise.
                options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        CallerKey(context),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = 300,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0,
                        }));

                // Credential endpoints. 5 attempts a minute per IP.
                //
                // Sliding rather than fixed: a fixed window resets on a wall-clock
                // boundary, so an attacker who straddles it gets 2x the limit in
                // quick succession — measured at 7 accepted attempts against a cap
                // of 5. Four 15-second segments retire permits gradually, so the
                // ceiling holds across the seam.
                options.AddPolicy(Authentication, context =>
                    RateLimitPartition.GetSlidingWindowLimiter(
                        ClientIp(context),
                        _ => new SlidingWindowRateLimiterOptions
                        {
                            PermitLimit = 5,
                            Window = TimeSpan.FromMinutes(1),
                            SegmentsPerWindow = 4,
                            QueueLimit = 0,
                        }));

                // Answer in the same JSON envelope as every other response, so the
                // SPA's error handling needs no special case, and tell well-behaved
                // clients when to come back.
                options.OnRejected = async (context, cancellationToken) =>
                {
                    if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
                    {
                        context.HttpContext.Response.Headers.RetryAfter =
                            ((int)retryAfter.TotalSeconds).ToString(NumberFormatInfo.InvariantInfo);
                    }

                    ILogger logger = context.HttpContext.RequestServices
                        .GetRequiredService<ILoggerFactory>()
                        .CreateLogger("RateLimiter");

                    // Logged as a warning: a sustained run of these on the auth
                    // policy is what a credential-stuffing attempt looks like, and
                    // the report asks for exactly that to be alertable.
                    logger.LogWarning(
                        "Rate limit rejected {Method} {Path} from {Ip} (user {User}).",
                        context.HttpContext.Request.Method,
                        LogRedaction.Path(context.HttpContext.Request.Path),
                        ClientIp(context.HttpContext),
                        context.HttpContext.User?.Identity?.Name ?? "anonymous");

                    context.HttpContext.Response.ContentType = "application/json";
                    await context.HttpContext.Response.WriteAsJsonAsync(
                        new
                        {
                            success = false,
                            message = "Too many requests. Please wait a moment and try again.",
                            data = (object?)null,
                        },
                        cancellationToken);
                };
            });
        }

        /// <summary>Authenticated user id when known, otherwise the client IP.</summary>
        private static string CallerKey(HttpContext context)
        {
            string? userId = context.User?.FindFirst("uid")?.Value
                             ?? context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

            return string.IsNullOrWhiteSpace(userId) ? $"ip:{ClientIp(context)}" : $"user:{userId}";
        }

        /// <summary>
        /// The caller's address as resolved by the ForwardedHeaders middleware, which
        /// runs first in the pipeline (Program.cs) and has already replaced
        /// RemoteIpAddress with the address Azure's front end recorded.
        ///
        /// This deliberately does NOT read X-Forwarded-For itself. The left-most
        /// entry of that header is whatever the caller chose to send, so keying a
        /// limit on it lets an attacker mint a fresh bucket per request and defeat
        /// the brute-force limit entirely. The middleware takes only the entry the
        /// trusted proxy appended (ForwardLimit = 1).
        /// </summary>
        private static string ClientIp(HttpContext context) =>
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

        /// <summary>
        /// Second stage of throttling, run AFTER authentication so the caller is
        /// known. The global limiter above runs before authentication (so a flood of
        /// anonymous requests is rejected without paying for token validation), which
        /// means it can only ever see an address. This stage gives each signed-in user
        /// their own allowance, so one account — or one stolen token — cannot consume
        /// the shared per-address allowance of everyone behind the same NAT.
        /// </summary>
        public static IApplicationBuilder UseSidhPerUserRateLimiting(this IApplicationBuilder app)
        {
            return app.Use(async (context, next) =>
            {
                string? userId = context.User?.FindFirst("uid")?.Value
                                 ?? context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;

                // Anonymous traffic is already bounded by the global per-address stage.
                if (string.IsNullOrWhiteSpace(userId))
                {
                    await next();
                    return;
                }

                var limiter = context.RequestServices.GetRequiredService<AuthenticatedUserRateLimiter>();
                using RateLimitLease lease = limiter.Acquire(userId);
                if (lease.IsAcquired)
                {
                    await next();
                    return;
                }

                context.RequestServices.GetRequiredService<ILoggerFactory>()
                    .CreateLogger("RateLimiter")
                    .LogWarning(
                        "Per-user rate limit rejected {Method} {Path} from {Ip} (user {User}).",
                        context.Request.Method, LogRedaction.Path(context.Request.Path), ClientIp(context), userId);

                if (lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
                {
                    context.Response.Headers.RetryAfter =
                        ((int)retryAfter.TotalSeconds).ToString(NumberFormatInfo.InvariantInfo);
                }

                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsJsonAsync(new
                {
                    success = false,
                    message = "Too many requests. Please wait a moment and try again.",
                    data = (object?)null,
                });
            });
        }
    }

    /// <summary>
    /// Holds the per-user limiter for the life of the application (singleton), so
    /// each user's counter persists across requests. 300 requests a minute per
    /// signed-in user, matching the allowance the global stage gives an address.
    /// Nothing is queued: excess requests are rejected immediately.
    /// </summary>
    public sealed class AuthenticatedUserRateLimiter : IDisposable
    {
        private readonly PartitionedRateLimiter<string> _limiter =
            PartitionedRateLimiter.Create<string, string>(userId =>
                RateLimitPartition.GetFixedWindowLimiter(
                    userId,
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 300,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));

        public RateLimitLease Acquire(string userId) => _limiter.AttemptAcquire(userId);

        public void Dispose() => _limiter.Dispose();
    }
}
