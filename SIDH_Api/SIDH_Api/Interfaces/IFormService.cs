using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Forms;

namespace SIDH_Api.Interfaces
{
    public interface IFormService
    {
        Task<ServiceResult<FormMetadataResponse>> UploadAsync(UploadFormRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<IReadOnlyList<FormMetadataResponse>>> GetFormsAsync(CancellationToken cancellationToken = default);

        Task<ServiceResult<FormMetadataResponse>> GetFormAsync(int formId, CancellationToken cancellationToken = default);

        Task<ServiceResult<FormMetadataResponse>> UpdateAsync(int formId, UpdateFormRequest request, int userId, CancellationToken cancellationToken = default);

        Task<ServiceResult<string>> DeleteAsync(int formId, int userId, CancellationToken cancellationToken = default);

        /// <summary>Validates a candidate token and returns which form to display.</summary>
        Task<ServiceResult<FormTokenResponse>> GetByTokenAsync(string token, CancellationToken cancellationToken = default);

        /// <summary>Stores a candidate submission (header + detail) and marks the recipient submitted.</summary>
        /// <summary>
        /// "Do not contact me": the person withdraws, using their own form link. Honoured even when the
        /// link has expired, because a person must always be able to say no. Adds them to the do-not-contact
        /// list for every channel.
        /// </summary>
        Task<ServiceResult<string>> OptOutAsync(string token, CancellationToken cancellationToken = default);

        /// <summary>
        /// Records that a form link was opened, and on what kind of device. Best effort and silent: an unknown or agent
        /// link records nothing, and nothing about the outcome is returned to the caller.
        /// </summary>
        Task RecordOpenAsync(string token, string? userAgent, int? screenWidth, int? screenHeight, bool? touch,
            CancellationToken cancellationToken = default);

        Task<ServiceResult<long>> SubmitAsync(SubmitFormRequest request, string? ipAddress, string? userAgent, CancellationToken cancellationToken = default);

        /// <summary>Returns the raw HTML template content for the given stored file name.</summary>
        Task<ServiceResult<string>> GetTemplateHtmlAsync(string fileName, CancellationToken cancellationToken = default);
    }
}
