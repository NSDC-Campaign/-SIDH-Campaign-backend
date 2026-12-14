namespace SIDH_Api.DTOs.Nsdc
{
    /// <summary>Body of POST api/nsdc-sync/auto-sync: turns the automatic (scheduled) sync on or off.</summary>
    public sealed class NsdcAutoSyncRequestDto
    {
        public bool Enabled { get; set; }
    }
}
