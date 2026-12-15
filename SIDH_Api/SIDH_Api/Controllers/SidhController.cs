using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs.Sidh;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/sidh")]
    [Authorize]
    public class SidhController : ControllerBase
    {
        private readonly ISidhCandidateService _sidh;
        private readonly IAuditService _audit;
        private readonly ILogger<SidhController> _logger;

        public SidhController(ISidhCandidateService sidh, IAuditService audit, ILogger<SidhController> logger)
        {
            _sidh = sidh;
            _audit = audit;
            _logger = logger;
        }

        /// <summary>Lists candidates from SIDH (reference, name, phone, gender), sourced live and not stored.</summary>
        [HttpGet("candidates")]
        public async Task<IActionResult> GetCandidates(CancellationToken cancellationToken)
        {
            try
            {
                IReadOnlyList<SidhCandidate> candidates = await _sidh.GetCandidatesAsync(cancellationToken);
                var data = candidates
                    .Select(c => new SidhCandidateSummary
                    {
                        ReferenceId = c.ReferenceId,
                        Name = c.FullName,
                        // Masked HERE, not in the browser. The interface already
                        // showed a masked number, but this response carried it in
                        // full — so the mask was decoration that anyone reading the
                        // traffic could strip (security assessment finding 4).
                        //
                        // Nothing in the app needs the real number on the client:
                        // sending and dialling resolve it from SIDH inside the
                        // server and hand it straight to the gateway.
                        Phone = PiiMasking.MaskPhone(c.MobileNumber),
                        Gender = c.Gender,
                        State = c.State,
                        StateId = c.StateId,
                    })
                    .ToList();

                // Reads of personal data are audited, not only writes: this call
                // returns the whole candidate directory, so who looked, and how much
                // they were shown, has to be answerable afterwards. The entity id
                // carries the number of records returned, never any of their content.
                int? userId = int.TryParse(
                    User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value, out int parsed)
                    ? parsed
                    : null;
                await _audit.LogAsync(userId, "ViewCandidateDirectory", "SidhCandidate",
                    $"{data.Count} records", cancellationToken);

                return Ok(new { success = true, message = "Success", data });
            }
            catch (CandidatesLoadingException ex)
            {
                // Just after a restart the candidate list is still being read: say so rather than "could not reach SIDH".
                return StatusCode(StatusCodes.Status503ServiceUnavailable, new { success = false, message = ex.Message, data = (object?)null });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed.");
                return StatusCode(StatusCodes.Status502BadGateway, new
                {
                    success = false,
                    message = "Could not reach SIDH.",
                    data = (object?)null,
                });
            }
        }
    }
}
