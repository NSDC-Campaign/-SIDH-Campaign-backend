using SIDH_Api.Integrations.Smartflo;

namespace SIDH_Api.Interfaces
{
    /// <summary>Records the outcome of calls the Smartflo dialer made for SIDH campaigns, so they show in the contact history.</summary>
    public interface ISmartfloCallEventService
    {
        /// <summary>
        /// Adds or updates the call log for one event. Returns false when the event could not be tied to a person and a
        /// campaign (it carries no reference ID, or the person has no recipient row for a matching campaign).
        /// </summary>
        Task<bool> ApplyAsync(SmartfloCallEvent callEvent, CancellationToken cancellationToken = default);
    }
}
