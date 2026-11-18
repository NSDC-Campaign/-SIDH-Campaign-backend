using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    public class AuditService : IAuditService
    {
        private const int DetailMaxLength = 500;

        private readonly SidhContext _db;
        private readonly IHttpContextAccessor _http;
        private readonly ILogger<AuditService> _logger;

        public AuditService(SidhContext db, IHttpContextAccessor http, ILogger<AuditService> logger)
        {
            _db = db;
            _http = http;
            _logger = logger;
        }

        public async Task LogAsync(
            int? userId,
            string action,
            string entityName,
            string? entityId,
            CancellationToken cancellationToken = default,
            string? detail = null)
        {
            try
            {
                // Where the action came from. Full address for staff and security events, the network
                // part only for candidates (see AuditRequestContext).
                (string? ip, string? userAgent) = AuditRequestContext.Capture(_http.HttpContext, userId, action);

                _db.AuditLogs.Add(new AuditLog
                {
                    UserId = userId,
                    Action = action,
                    EntityName = entityName,
                    EntityId = entityId,
                    CreatedDate = DateTime.UtcNow,
                    IpAddress = ip,
                    UserAgent = userAgent,
                    Detail = detail is { Length: > DetailMaxLength } ? detail[..DetailMaxLength] : detail,
                });

                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                // Auditing must never break the operation it records.
                _logger.LogWarning(ex, "Failed to write audit log ({Action} on {Entity} #{EntityId}).",
                    action, entityName, entityId);
            }
        }
    }
}
