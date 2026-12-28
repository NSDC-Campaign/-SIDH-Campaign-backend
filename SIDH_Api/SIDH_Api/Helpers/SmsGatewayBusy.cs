namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Tata Tele runs only a few campaigns at a time and refuses any more until some finish ("Maximum Limit Of 3 Active
    /// Campaigns Reached", HTTP 429). Nothing is wrong and nothing was sent: the operator only has to wait and send again.
    /// </summary>
    public static class SmsGatewayBusy
    {
        /// <summary>Read from the saved error text, so sends that stopped before this existed are recognised too.</summary>
        public static bool Is(string? error) =>
            error is not null
            && (error.Contains("(HTTP 429)", StringComparison.OrdinalIgnoreCase)
                || error.Contains("Active Campaigns Reached", StringComparison.OrdinalIgnoreCase));

        /// <summary>For a single SMS or a test: plain words first, then the original error. Other errors stay as they are.</summary>
        public static string Explain(string error) =>
            Is(error)
                ? "Tata Tele is busy with earlier campaigns, so this SMS was not sent. Please wait for some time and try again. "
                    + $"Original error: {error}"
                : error;
    }
}
