using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Corrections;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Correction of the answers a person submitted (right to correction). Privacy administration, so every endpoint needs
    /// the DataProtection policy, which is closed to all but the super-admin until a role list is configured.
    /// </summary>
    [ApiController]
    [Route("api/corrections")]
    [Authorize]
    public class CorrectionsController : ControllerBase
    {
        public const string ViewAction = "ViewPersonAnswers";

        private readonly ICorrectionService _corrections;
        private readonly IAuditService _audit;

        public CorrectionsController(ICorrectionService corrections, IAuditService audit)
        {
            _corrections = corrections;
            _audit = audit;
        }

        /// <summary>One person's submitted answers and the corrections already made.</summary>
        [HttpGet("person/{referenceId}")]
        public async Task<IActionResult> GetPerson(string referenceId, CancellationToken cancellationToken)
        {
            ServiceResult<PersonAnswers> result = await _corrections.GetPersonAsync(referenceId, cancellationToken);
            if (result.Success && result.Data is { } person)
            {
                // Who looked up one person's answers is recorded; the reference ID is an identifier, not their details.
                int viewer = GetUserId();
                await _audit.LogAsync(viewer > 0 ? viewer : null, ViewAction, "Person", person.ReferenceId,
                    CancellationToken.None, $"{person.Responses.Count} response(s) shown");
            }

            return ToActionResult(result);
        }

        /// <summary>Corrects one or more answers on a response. Needs a reason and the Client's request number.</summary>
        [HttpPost]
        public async Task<IActionResult> Correct([FromBody] CorrectResponseRequest request, CancellationToken cancellationToken) =>
            ToActionResult(await _corrections.CorrectAsync(request, GetUserId(), cancellationToken));

        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            return int.TryParse(value, out int userId) ? userId : 0;
        }

        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new { success = result.Success, message = result.Message, data = result.Data });
    }
}
