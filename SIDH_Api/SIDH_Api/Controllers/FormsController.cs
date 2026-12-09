using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Forms;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/forms")]
    [Authorize]
    public class FormsController : ControllerBase
    {
        private readonly IFormService _formService;

        public FormsController(IFormService formService)
        {
            _formService = formService;
        }

        // ---------------------------------------------------------- Admin
        [HttpPost("upload")]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(3 * 1024 * 1024)]
        public async Task<IActionResult> Upload([FromForm] UploadFormRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _formService.UploadAsync(request, GetUserId(), cancellationToken));
        }

        [HttpGet]
        public async Task<IActionResult> GetForms(CancellationToken cancellationToken)
        {
            return ToActionResult(await _formService.GetFormsAsync(cancellationToken));
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetForm(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _formService.GetFormAsync(id, cancellationToken));
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> UpdateForm(int id, [FromBody] UpdateFormRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _formService.UpdateAsync(id, request, GetUserId(), cancellationToken));
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> DeleteForm(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _formService.DeleteAsync(id, GetUserId(), cancellationToken));
        }

        // ---------------------------------------------------------- Candidate (anonymous, token-authenticated)
        [HttpGet("token/{token}")]
        [AllowAnonymous]
        public async Task<IActionResult> GetByToken(string token, CancellationToken cancellationToken)
        {
            return ToActionResult(await _formService.GetByTokenAsync(token, cancellationToken));
        }

        /// <summary>
        /// Counts a form link being opened, and on what kind of device. Called by form-open.js, a small script the form
        /// page loads before anything else, as an image request so that it also works on keypad-phone browsers that cannot
        /// run the form itself. Always answers with the same blank image, whether or not the link was valid.
        /// c = the link value, w / h = screen width and height, t = 1 when the screen is a touch screen.
        /// </summary>
        [HttpGet("open")]
        [AllowAnonymous]
        public async Task<IActionResult> RecordOpen(
            [FromQuery(Name = "c")] string? code,
            [FromQuery(Name = "w")] int? screenWidth,
            [FromQuery(Name = "h")] int? screenHeight,
            [FromQuery(Name = "t")] int? touch,
            CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(code))
            {
                await _formService.RecordOpenAsync(
                    code.Trim(),
                    Request.Headers.UserAgent.ToString(),
                    screenWidth is > 0 and < 20000 ? screenWidth : null,
                    screenHeight is > 0 and < 20000 ? screenHeight : null,
                    touch is null ? null : touch == 1,
                    cancellationToken);
            }

            Response.Headers.CacheControl = "no-store";
            return File(BlankGif, "image/gif");
        }

        /// <summary>A transparent 1×1 GIF.</summary>
        private static readonly byte[] BlankGif = Convert.FromBase64String("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");

        /// <summary>"Do not contact me": the person withdraws from their own form link.</summary>
        [HttpPost("token/{token}/opt-out")]
        [AllowAnonymous]
        public async Task<IActionResult> OptOut(string token, CancellationToken cancellationToken)
        {
            return ToActionResult(await _formService.OptOutAsync(token, cancellationToken));
        }

        [HttpPost("submit")]
        [AllowAnonymous]
        public async Task<IActionResult> Submit([FromBody] SubmitFormRequest request, CancellationToken cancellationToken)
        {
            string? ip = HttpContext.Connection.RemoteIpAddress?.ToString();
            string? userAgent = Request.Headers.UserAgent.ToString();
            return ToActionResult(await _formService.SubmitAsync(request, ip, userAgent, cancellationToken));
        }

        // ---------------------------------------------------------- Static template content
        // Served from a controller (not static-file middleware) so CORS and filename
        // validation apply. Returns raw HTML, not the JSON envelope.
        [HttpGet("/forms/{filename}")]
        [AllowAnonymous]
        public async Task<IActionResult> GetTemplate(string filename, CancellationToken cancellationToken)
        {
            ServiceResult<string> result = await _formService.GetTemplateHtmlAsync(filename, cancellationToken);
            if (!result.Success || result.Data is null)
            {
                return StatusCode(result.StatusCode, new { success = false, message = result.Message, data = (string?)null });
            }

            return Content(result.Data, "text/html; charset=utf-8");
        }

        // ------------------------------------------------------------- Helpers
        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier)
                             ?? User.FindFirstValue("sub");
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
