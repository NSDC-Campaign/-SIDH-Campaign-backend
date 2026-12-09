namespace SIDH_Api.Integrations.Dialer
{
    /// <summary>Outbound dialer settings (bound from the "Dialer" section). The dialer itself is Tata Smartflo.</summary>
    public class DialerSettings
    {
        public const string Smartflo = "Smartflo";

        /// <summary>
        /// Candidates one push call sends with "Select all" (the page makes further calls for the rest). Kept small so a
        /// call ends well inside Azure's 230-second limit for a request even at the dialer's request rate; larger ones
        /// were cut off with 504 Gateway Timeout. Between 100 and 5000.
        /// </summary>
        public int PushChunkSize { get; set; } = 1000;
    }
}
