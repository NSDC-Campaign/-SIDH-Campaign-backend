using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.SmsTemplates;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using SIDH_Api.Services;

namespace SIDH_Api.Controllers
{
    [ApiController]
    [Route("api/sms-templates")]
    [Authorize]
    public class SmsTemplatesController : ControllerBase
    {
        private readonly ISmsTemplateService _templates;

        public SmsTemplatesController(ISmsTemplateService templates)
        {
            _templates = templates;
        }

        [HttpGet]
        public async Task<IActionResult> GetTemplates(CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.GetTemplatesAsync(cancellationToken));
        }

        /// <summary>The approved templates from Tata Tele, for the campaign form. <c>refresh</c> asks Tata again at once.</summary>
        [HttpGet("tata")]
        public async Task<IActionResult> GetTataTemplates(
            [FromServices] ITataSmsTemplates tata, [FromQuery] bool refresh, CancellationToken cancellationToken)
        {
            TataSmsTemplateList list = await tata.ListAsync(refresh, GetUserId(), cancellationToken);
            return ToActionResult(ServiceResult<TataSmsTemplateList>.Ok(list, list.Reason ?? "Success"));
        }

        [HttpGet("{id:int}")]
        public async Task<IActionResult> GetTemplate(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.GetTemplateAsync(id, cancellationToken));
        }

        [HttpPost]
        public async Task<IActionResult> Create([FromBody] CreateSmsTemplateRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.CreateAsync(request, GetUserId(), cancellationToken));
        }

        [HttpPut("{id:int}")]
        public async Task<IActionResult> Update(int id, [FromBody] UpdateSmsTemplateRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.UpdateAsync(id, request, GetUserId(), cancellationToken));
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Delete(int id, CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.DeleteAsync(id, GetUserId(), cancellationToken));
        }

        /// <summary>Registers the template with the active SMS provider (MSG91) to obtain a sendable template id.</summary>
        [HttpPost("{id:int}/register")]
        public async Task<IActionResult> Register(int id, [FromBody] RegisterSmsTemplateRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.RegisterWithProviderAsync(id, request ?? new RegisterSmsTemplateRequest(), GetUserId(), cancellationToken));
        }

        [HttpPost("{id:int}/languages")]
        public async Task<IActionResult> UpsertLanguage(int id, [FromBody] UpsertSmsTemplateLanguageRequest request, CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.UpsertLanguageAsync(id, request, GetUserId(), cancellationToken));
        }

        [HttpDelete("languages/{templateLanguageId:int}")]
        public async Task<IActionResult> DeleteLanguage(int templateLanguageId, CancellationToken cancellationToken)
        {
            return ToActionResult(await _templates.DeleteLanguageAsync(templateLanguageId, GetUserId(), cancellationToken));
        }

        /// <summary>The approved dynamic variables usable in template content.</summary>
        [HttpGet("variables")]
        public IActionResult GetApprovedVariables()
        {
            return Ok(new { success = true, message = "Success", data = TemplateVariables.Approved });
        }

        // ------------------------------------------------------------- Helpers
        private int GetUserId()
        {
            string? value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
            return int.TryParse(value, out int userId) ? userId : 0;
        }

        private IActionResult ToActionResult<T>(ServiceResult<T> result) =>
            StatusCode(result.StatusCode, new { success = result.Success, message = result.Message, data = result.Data });
    }
}
