using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Users;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    /// <summary>
    /// Staff accounts, for administrators (policy UserManagement, see RoleAccessConvention). Which accounts and roles an
    /// administrator may touch is decided per user in <see cref="IUserService"/>.
    /// </summary>
    [ApiController]
    [Route("api/users")]
    [Authorize]
    public class UsersController : ControllerBase
    {
        private readonly IUserService _users;

        public UsersController(IUserService users)
        {
            _users = users;
        }

        [HttpGet]
        public async Task<IActionResult> List(CancellationToken cancellationToken) =>
            ToActionResult(await _users.ListAsync(GetUserId(), cancellationToken));

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateUserRequest request, CancellationToken cancellationToken) =>
            ToActionResult(await _users.CreateAsync(request, GetUserId(), cancellationToken));

        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateUserRequest request, CancellationToken cancellationToken) =>
            ToActionResult(await _users.UpdateAsync(id, request, GetUserId(), cancellationToken));

        [HttpPost("{id:int}/invite")]
        public async Task<IActionResult> ResendInvite(int id, CancellationToken cancellationToken) =>
            ToActionResult(await _users.ResendInviteAsync(id, GetUserId(), cancellationToken));

        [HttpPost("{id:int}/deactivate")]
        public async Task<IActionResult> Deactivate(int id, CancellationToken cancellationToken) =>
            ToActionResult(await _users.SetActiveAsync(id, active: false, GetUserId(), cancellationToken));

        [HttpPost("{id:int}/activate")]
        public async Task<IActionResult> Activate(int id, CancellationToken cancellationToken) =>
            ToActionResult(await _users.SetActiveAsync(id, active: true, GetUserId(), cancellationToken));

        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            return int.TryParse(value, out int userId) ? userId : 0;
        }

        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new
            {
                success = result.Success,
                message = result.Message,
                data = result.Data
            });
    }
}
