using SIDH_Api.DTOs;
using SIDH_Api.DTOs.ContactHistory;

namespace SIDH_Api.Interfaces
{
    /// <summary>How often, and on which channels, one person has been contacted.</summary>
    public interface IContactHistoryService
    {
        Task<ServiceResult<ContactHistoryResponse>> GetAsync(string referenceId, CancellationToken cancellationToken = default);
    }
}
