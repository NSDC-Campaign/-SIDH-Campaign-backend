using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Corrections;

namespace SIDH_Api.Interfaces
{
    /// <summary>
    /// Correcting the answers a person submitted (DPDP right to correction). Every changed answer keeps its old and new
    /// value, who changed it, when, why, and the Client's request number.
    /// </summary>
    public interface ICorrectionService
    {
        /// <summary>One person's submitted answers with the corrections already made, so staff can find the response to correct.</summary>
        Task<ServiceResult<PersonAnswers>> GetPersonAsync(string referenceId, CancellationToken cancellationToken = default);

        /// <summary>Applies the changes to one response. Refused while a legal hold covers the response.</summary>
        Task<ServiceResult<CorrectionResult>> CorrectAsync(CorrectResponseRequest request, int userId, CancellationToken cancellationToken = default);
    }
}
