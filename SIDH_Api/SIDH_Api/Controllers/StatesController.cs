using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/states")]
    [Authorize]
    public class StatesController : ControllerBase
    {
        private readonly IStateService _stateService;

        public StatesController(IStateService stateService)
        {
            _stateService = stateService;
        }

        [HttpGet]
        public async Task<IActionResult> GetStates(CancellationToken cancellationToken)
        {
            return ToActionResult(await _stateService.GetStatesAsync(cancellationToken));
        }

        /// <summary>Languages a campaign can target, each with its states.</summary>
        [HttpGet("languages")]
        public async Task<IActionResult> GetLanguages(CancellationToken cancellationToken)
        {
            return ToActionResult(await _stateService.GetLanguagesAsync(cancellationToken));
        }

        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new { success = result.Success, message = result.Message, data = result.Data });
    }
}
