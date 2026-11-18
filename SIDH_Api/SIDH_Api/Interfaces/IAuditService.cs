namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Cross-cutting audit trail. Writes are best-effort: a logging failure is
    /// swallowed so it can never fail the business operation being audited.
    /// </summary>
    public interface IAuditService
    {
        /// <param name="detail">
        /// Optional short, NON-personal context for the event (a count, a reason). Never candidate
        /// data. The caller's address and device summary are captured automatically from the
        /// current request.
        /// </param>
        Task LogAsync(
            int? userId,
            string action,
            string entityName,
            string? entityId,
            CancellationToken cancellationToken = default,
            string? detail = null);
    }
}
