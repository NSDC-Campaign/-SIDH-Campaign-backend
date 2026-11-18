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
    }
}
