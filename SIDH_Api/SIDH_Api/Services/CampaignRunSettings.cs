namespace SIDH_Api.Services
{
    /// <summary>
    /// Background sending (bound from the "CampaignRuns" section). The defaults send about 10 SMS a second, 36,000 an
    /// hour, so 2 lakh candidates take about 5.5 hours. Raise MaxPerSecond once Tata Tele confirms the account's limit.
    /// </summary>
    public class CampaignRunSettings
    {
        /// <summary>Turns the background worker off (runs can still be started; they wait until it is on again).</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Candidates per batch. Progress is saved, and Pause and Stop are noticed, after every batch.</summary>
        public int BatchSize { get; set; } = 100;

        /// <summary>Messages sent at the same time within a batch.</summary>
        public int MaxParallelSends { get; set; } = 4;

        /// <summary>Most messages started per second across the run (0 = no limit). Keep under the gateway's limit.</summary>
        public double MaxPerSecond { get; set; } = 10;

        /// <summary>How often the worker looks for a run to work on.</summary>
        public int PollSeconds { get; set; } = 5;

        /// <summary>
        /// How long one server holds a run before another may take it over. Renewed after every batch, so it only
        /// matters when a server dies mid-run: the run then carries on elsewhere (or after restart) this much later.
        /// </summary>
        public int LeaseSeconds { get; set; } = 600;

        public int EffectiveBatchSize => Math.Clamp(BatchSize, 10, 1000);

        public int EffectiveParallelSends => Math.Clamp(MaxParallelSends, 1, 16);

        public TimeSpan PollInterval => TimeSpan.FromSeconds(Math.Clamp(PollSeconds, 1, 60));

        public TimeSpan Lease => TimeSpan.FromSeconds(Math.Max(LeaseSeconds, 120));
    }
}
