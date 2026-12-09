using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Retries a database call that failed for a reason Azure SQL is known to give for a few seconds (failover,
    /// maintenance, a paused serverless database resuming, throttling: EF Core's own list), plus a timeout while a
    /// connection was being OPENED. Retrying an open is always safe, because nothing has run yet. A timeout of a
    /// running query is not added: that query may have done its work, and re-running a slow query only makes it slower.
    ///
    /// With this strategy on, a block that opens its own transaction must run inside
    /// <c>Database.CreateExecutionStrategy().ExecuteAsync(...)</c>, so the whole block is retried together.
    /// </summary>
    public sealed class SqlRetryStrategy : SqlServerRetryingExecutionStrategy
    {
        public const int MaxRetries = 3;
        public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(5);

        public SqlRetryStrategy(ExecutionStrategyDependencies dependencies)
            : base(dependencies, MaxRetries, MaxDelay, errorNumbersToAdd: null)
        {
        }

        protected override bool ShouldRetryOn(Exception exception) =>
            base.ShouldRetryOn(exception) || IsConnectionOpenTimeout(exception);

        public static bool IsConnectionOpenTimeout(Exception exception) =>
            exception is SqlException sql && IsConnectionOpenTimeout(sql.Number, sql.Message);

        /// <summary>
        /// SqlClient reports every timeout as number -2; only the one raised while connecting starts with
        /// "Connection Timeout Expired" (a running query's says "Execution Timeout Expired").
        /// </summary>
        public static bool IsConnectionOpenTimeout(int number, string? message) =>
            number == -2 && message is not null
            && message.StartsWith("Connection Timeout Expired", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// The database could not be reached in time: the retries ran out on a brief fault (EF Core then throws
        /// <see cref="RetryLimitExceededException"/>), or a connection could not be opened. Used to answer
        /// "busy, try again" instead of a generic error.
        /// </summary>
        public static bool IsUnavailable(Exception exception)
        {
            for (Exception? e = exception; e is not null; e = e.InnerException)
            {
                if (e is RetryLimitExceededException || IsConnectionOpenTimeout(e))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
