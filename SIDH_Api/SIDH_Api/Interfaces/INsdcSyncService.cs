using SIDH_Api.DTOs.Nsdc;

namespace SIDH_Api.Interfaces
{
    public interface INsdcSyncService
    {
        /// <summary>
        /// "Sync now" (every state), "Sync selected states" or "Sync by date": queues a run for the worker.
        /// <paramref name="states"/> are spelled as NSDC's state filter expects them; none means every state. With
        /// <paramref name="fromDate"/> and <paramref name="toDate"/> (checked with NsdcSyncService.CheckDates), only
        /// certificates issued in those dates are fetched, and no record is marked "not seen". Returns the queued or
        /// already running run's id, and whether it was newly queued (false when one was already waiting or running).
        /// </summary>
        Task<(int RunId, bool Queued)> RequestRunAsync(
            int? userId, IReadOnlyCollection<string>? states = null, DateOnly? fromDate = null, DateOnly? toDate = null,
            CancellationToken cancellationToken = default);

        /// <summary>
        /// For the worker: ends runs that stopped part-way, then claims the next queued run, or starts the scheduled run
        /// when it is due. Returns the run to process, or null when there is nothing to do.
        /// </summary>
        Task<int?> ClaimNextAsync(CancellationToken cancellationToken = default);

        /// <summary>Fetches every page of every configured scheme (all states, or the run's states) and stores it. Never throws for a failed sync: the run records the error.</summary>
        Task ProcessAsync(int runId, CancellationToken cancellationToken = default);

        /// <summary>
        /// Turns the automatic (scheduled) sync on or off; it is off until a user turns it on. Returns false when it was
        /// already as asked. Turning it off does not stop a sync that is already running.
        /// </summary>
        Task<bool> SetAutoSyncAsync(bool enabled, int? userId, CancellationToken cancellationToken = default);

        /// <summary>Settings, counts and recent runs for the sync status page. No names or numbers.</summary>
        Task<NsdcSyncStatusDto> GetStatusAsync(CancellationToken cancellationToken = default);
    }
}
