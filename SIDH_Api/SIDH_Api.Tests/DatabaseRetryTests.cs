using Microsoft.EntityFrameworkCore.Storage;
using SIDH_Api.Helpers;
using Xunit;

namespace SIDH_Api.Tests
{
    /// <summary>Which database failures are retried, and which ones login reports as "busy, try again".</summary>
    public class DatabaseRetryTests
    {
        // The message from the failed live login (Azure SQL, 24 Nov 2026), shortened.
        private const string ConnectTimeout =
            "Connection Timeout Expired.  The timeout period elapsed during the post-login phase.";

        [Fact]
        public void A_timeout_while_connecting_is_retried()
        {
            Assert.True(SqlRetryStrategy.IsConnectionOpenTimeout(-2, ConnectTimeout));
        }

        [Theory]
        [InlineData(-2, "Execution Timeout Expired.  The timeout period elapsed prior to completion of the operation.")]
        [InlineData(2627, "Violation of PRIMARY KEY constraint")]
        [InlineData(-2, null)]
        public void A_running_query_that_timed_out_or_any_other_error_is_not(int number, string? message)
        {
            Assert.False(SqlRetryStrategy.IsConnectionOpenTimeout(number, message));
        }

        [Fact]
        public void Running_out_of_retries_is_reported_as_unavailable_even_when_wrapped()
        {
            var exhausted = new RetryLimitExceededException("Maximum number of retries (3) exceeded.", new TimeoutException());

            Assert.True(SqlRetryStrategy.IsUnavailable(exhausted));
            Assert.True(SqlRetryStrategy.IsUnavailable(new InvalidOperationException("outer", exhausted)));
        }

        [Fact]
        public void Other_failures_are_not_reported_as_unavailable()
        {
            Assert.False(SqlRetryStrategy.IsUnavailable(new InvalidOperationException("A bug.")));
            Assert.False(SqlRetryStrategy.IsUnavailable(new TimeoutException()));
        }

        [Fact]
        public void The_retry_limits_stay_short_enough_for_a_login()
        {
            Assert.Equal(3, SqlRetryStrategy.MaxRetries);
            Assert.Equal(TimeSpan.FromSeconds(5), SqlRetryStrategy.MaxDelay);
        }
    }
}
