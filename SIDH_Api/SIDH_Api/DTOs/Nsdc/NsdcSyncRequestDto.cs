namespace SIDH_Api.DTOs.Nsdc
{
    /// <summary>The body of "Sync now": no states (or none at all) syncs every state.</summary>
    public sealed class NsdcSyncRequestDto
    {
        /// <summary>The states to sync, as offered in the status's StateOptions.</summary>
        public List<string>? States { get; set; }
    }
}
