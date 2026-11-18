namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Adds the browser-level security headers the security assessment called for
    /// (findings 11 "Clickjacking" and 12 "Missing Security Headers").
    ///
    /// This is an API, not a page-serving app: almost every response is JSON to a
    /// same-origin XHR. The headers below are therefore deliberately strict — there
    /// is no legitimate reason to frame an API response, embed a script in it, or
    /// leak its URL in a Referer. The only pages served from this origin are Swagger
    /// (development only) and the form templates under wwwroot/forms, which are
    /// fetched as text by the SPA rather than rendered here.
    ///
    /// HSTS is applied by ASP.NET's own UseHsts in production rather than duplicated
    /// here, so the max-age and preload policy stay in one place.
    /// </summary>
    public class SecurityHeadersMiddleware
    {
        private readonly RequestDelegate _next;

        public SecurityHeadersMiddleware(RequestDelegate next) => _next = next;

        public async Task InvokeAsync(HttpContext context)
        {
            IHeaderDictionary headers = context.Response.Headers;

            // Set on the way out rather than after _next: once the response has begun
            // the headers are already on the wire and any change is silently dropped.
            context.Response.OnStarting(() =>
            {
                // Clickjacking. frame-ancestors is the modern control and takes
                // precedence where supported; X-Frame-Options covers older browsers
                // that ignore CSP. Nothing here is ever meant to be framed.
                Set(headers, "X-Frame-Options", "DENY");

                // MIME-type sniffing: a JSON body must never be re-interpreted as
                // HTML or script by a browser guessing at its content.
                Set(headers, "X-Content-Type-Options", "nosniff");

                // Referrer: API paths can carry identifiers, so send an origin at
                // most, and nothing at all when leaving HTTPS.
                Set(headers, "Referrer-Policy", "strict-origin-when-cross-origin");

                // No browser feature this API returns needs camera, microphone or
                // geolocation; deny them rather than inherit a permissive default.
                Set(headers, "Permissions-Policy", "camera=(), microphone=(), geolocation=(), payment=()");

                // CSP for API responses: deny everything by default. A JSON payload
                // loads no scripts, styles, images or frames, so the only directive
                // that needs to permit anything is the one Swagger UI relies on —
                // and Swagger is registered in development only.
                Set(headers, "Content-Security-Policy", BuildCsp(context));

                // Legacy cross-domain policy files are not served here.
                Set(headers, "X-Permitted-Cross-Domain-Policies", "none");

                // API responses carry personal data (the candidate directory, a form's
                // pre-filled details) and session tokens. Tell browsers and any proxy in
                // between not to keep a copy, so nothing lingers in a shared computer's
                // cache. Scoped to /api so the form templates and static files keep their
                // normal caching.
                if (context.Request.Path.StartsWithSegments("/api"))
                {
                    Set(headers, "Cache-Control", "no-store");
                    Set(headers, "Pragma", "no-cache");
                }

                return Task.CompletedTask;
            });

            await _next(context);
        }

        /// <summary>
        /// A locked-down policy for API responses, relaxed just enough for the
        /// Swagger UI page (which is served from this origin and needs its own
        /// inline bootstrap script and styles). Swagger is development-only, so
        /// production never sees the relaxed form.
        /// </summary>
        private static string BuildCsp(HttpContext context)
        {
            bool isSwagger = context.Request.Path.StartsWithSegments("/swagger");

            return isSwagger
                ? "default-src 'self'; img-src 'self' data:; script-src 'self' 'unsafe-inline'; "
                  + "style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'"
                : "default-src 'none'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'; sandbox";
        }

        /// <summary>
        /// Writes a header only when nothing upstream has already set it, so an
        /// explicit value from a controller or a reverse proxy still wins.
        /// </summary>
        private static void Set(IHeaderDictionary headers, string name, string value)
        {
            if (!headers.ContainsKey(name))
            {
                headers[name] = value;
            }
        }
    }
}
