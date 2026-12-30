using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using SIDH_Api.DTOs.Nsdc;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// The NSDC candidate sync: its status (settings, counts, recent runs; never names or numbers), "Sync now", "Sync states",
    /// "Sync by date", "Stop sync" and the automatic-sync switch.
    /// Reading needs reporting access; starting a sync or changing the switch needs candidate-directory access (see RoleAccessConvention).
    /// </summary>
    [ApiController]
    [Route("api/nsdc-sync")]
    [Authorize]
    public class NsdcSyncController : ControllerBase
    {
        private readonly INsdcSyncService _sync;
        private readonly IAuditService _audit;

        public NsdcSyncController(INsdcSyncService sync, IAuditService audit)
        {
            _sync = sync;
            _audit = audit;
        }

        [HttpGet("status")]
        public async Task<IActionResult> Status(CancellationToken cancellationToken)
        {
            var data = await _sync.GetStatusAsync(cancellationToken);
            return Ok(new { success = true, message = "Success", data });
        }

        /// <summary>
        /// Queues a sync now: of every state, or only of the states in the body (as offered in the status's
        /// StateOptions); of every certificate, or only of those issued from FromDate to ToDate. When one is already
        /// waiting or running, that one is returned instead.
        /// </summary>
        [HttpPost("run")]
        public async Task<IActionResult> Run(
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] NsdcSyncRequestDto? request, CancellationToken cancellationToken)
        {
            var status = await _sync.GetStatusAsync(cancellationToken);
            if (!status.TablesExist)
            {
                return BadRequest(new { success = false, message = "The sync tables do not exist yet. Run Scripts/2026-12-11_NsdcCandidates.sql first.", data = (object?)null });
            }

            if (status.MissingSettings.Count > 0)
            {
                return BadRequest(new { success = false, message = "The sync is not configured. Missing settings: " + string.Join(", ", status.MissingSettings) + ".", data = (object?)null });
            }

            // States are checked against the known list, so a typing mistake is not sent to NSDC as a filter.
            List<string> states = new();
            foreach (string asked in request?.States ?? new List<string>())
            {
                string clean = NsdcSyncService.CleanState(asked);
                if (clean.Length == 0)
                {
                    continue;
                }

                if (!status.StateOptions.Contains(clean, StringComparer.Ordinal))
                {
                    return BadRequest(new { success = false, message = $"Unknown state: {asked}.", data = (object?)null });
                }

                states.Add(clean);
            }

            if (request?.States is { Count: > 0 } && states.Count == 0)
            {
                return BadRequest(new { success = false, message = "Choose at least one state.", data = (object?)null });
            }

            if (states.Distinct().Count() > NsdcSyncService.MaxStates)
            {
                return BadRequest(new { success = false, message = $"Choose at most {NsdcSyncService.MaxStates} states, or sync every state.", data = (object?)null });
            }

            DateOnly? fromDate = request?.FromDate, toDate = request?.ToDate;
            if (NsdcSyncService.CheckDates(fromDate, toDate, NsdcSyncService.TodayIst(DateTime.UtcNow)) is string dateProblem)
            {
                return BadRequest(new { success = false, message = dateProblem, data = (object?)null });
            }

            bool dated = fromDate is not null;
            int? userId = CurrentUserId();
            (int runId, bool queued) = await _sync.RequestRunAsync(userId, states.Count == 0 ? null : states, fromDate, toDate, cancellationToken);
            if (queued)
            {
                string action = dated ? "StartCandidateDateSync" : states.Count == 0 ? "StartCandidateSync" : "StartCandidateStateSync";
                await _audit.LogAsync(userId, action, "NsdcSyncRun", runId.ToString(), cancellationToken);
            }

            string what = (dated ? $"Sync of certificates issued {NsdcSyncService.DatesText(fromDate, toDate)}" : "Sync")
                + (states.Count == 0 ? (dated ? " (all states)" : "") : $" for {states.Distinct().Count()} state(s)");
            return Ok(new
            {
                success = true,
                message = queued
                    ? $"{what} queued. It starts within a minute."
                    : "A sync is already waiting or running. Try again when it has finished.",
                data = new { runId, queued },
            });
        }

        /// <summary>
        /// Stops a waiting or running sync, manual or automatic, without restarting the app. The records saved so far are
        /// kept, and starting the same sync again continues from there.
        /// </summary>
        [HttpPost("{runId:int}/stop")]
        public async Task<IActionResult> Stop(int runId, CancellationToken cancellationToken)
        {
            int? userId = CurrentUserId();
            NsdcStopResult result = await _sync.RequestStopAsync(runId, userId, cancellationToken);
            if (result == NsdcStopResult.NotRunning)
            {
                return Conflict(new { success = false, message = "This sync has already ended.", data = (object?)null });
            }

            if (result != NsdcStopResult.AlreadyStopping)
            {
                await _audit.LogAsync(userId, "StopCandidateSync", "NsdcSyncRun", runId.ToString(), cancellationToken);
            }

            return Ok(new
            {
                success = true,
                message = result == NsdcStopResult.Stopped ? "The sync was stopped before it started." : "Stopping the sync. This takes a few seconds.",
                data = new { runId, stopped = result == NsdcStopResult.Stopped },
            });
        }

        /// <summary>
        /// Turns the automatic (scheduled) sync on or off. It is off until a user turns it on; turning it off stops
        /// future scheduled syncs and their retries, not a sync that is already running.
        /// </summary>
        [HttpPost("auto-sync")]
        public async Task<IActionResult> AutoSync([FromBody] NsdcAutoSyncRequestDto request, CancellationToken cancellationToken)
        {
            if (request.Enabled && !(await _sync.GetStatusAsync(cancellationToken)).ScheduleEnabled)
            {
                return BadRequest(new { success = false, message = "The scheduled sync is turned off in the server settings (NsdcApi:ScheduleEnabled), so it cannot be turned on here.", data = (object?)null });
            }

            int? userId = CurrentUserId();
            bool changed = await _sync.SetAutoSyncAsync(request.Enabled, userId, cancellationToken);
            if (changed)
            {
                await _audit.LogAsync(userId, request.Enabled ? "EnableCandidateAutoSync" : "DisableCandidateAutoSync", "Setting", NsdcSyncService.AutoSyncSettingKey, cancellationToken);
            }

            return Ok(new
            {
                success = true,
                message = request.Enabled
                    ? "Automatic sync is on. It runs on the next scheduled date."
                    : "Automatic sync is off. Only Sync all states and Sync states start a sync now; a sync already running is not stopped.",
                data = new { enabled = request.Enabled, changed },
            });
        }

        private int? CurrentUserId() =>
            int.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out int parsed) ? parsed : null;
    }
}
