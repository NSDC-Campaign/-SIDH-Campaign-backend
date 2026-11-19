namespace SIDH_Api.Integrations.Dialer
{
    /// <summary>Which outbound dialer the application uses (bound from the "Dialer" section).</summary>
    public class DialerSettings
    {
        public const string Ozonetel = "Ozonetel";
        public const string Smartflo = "Smartflo";

        /// <summary>"Smartflo" (the default) or "Ozonetel" (no longer used, kept only so an old setting still resolves).</summary>
        public string Provider { get; set; } = Smartflo;

        public bool UsesSmartflo => string.Equals(Provider, Smartflo, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// Candidates one push call sends with "Select all" (the page makes further calls for the rest). Kept small so a
        /// call ends well inside Azure's 230-second limit for a request even at the dialer's request rate; larger ones
        /// were cut off with 504 Gateway Timeout. Between 100 and 5000.
        /// </summary>
        public int PushChunkSize { get; set; } = 1000;
    }
}
