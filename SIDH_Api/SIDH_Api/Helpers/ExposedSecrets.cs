namespace SIDH_Api.Helpers
{
    /// <summary>
    /// SHA-256 hashes (never the values) of secrets that were committed to source control
    /// or shipped in a deployment package, and so must be treated as exposed.
    ///
    /// <see cref="SecurityConfigurationGuard"/> compares the running configuration against
    /// these. If a rotated deployment is still using one, it logs a warning, and refuses to
    /// start when Security:RefuseExposedSecrets is true. That turns "remember to rotate" into
    /// something the application checks, and stops an old value quietly coming back (for
    /// example from a restored backup of a configuration file).
    ///
    /// Generated 2026-10-16 from the configuration at that date. A hash cannot be reversed,
    /// but a short or guessable secret can still be confirmed offline by guessing, so this
    /// list is a reason to rotate, not a substitute for rotating.
    /// </summary>
    public static class ExposedSecrets
    {
        public sealed record Entry(string ConfigKey, string Sha256Hex);

        /// <summary>
        /// A ConfigKey ending in "#Password" refers to the Password= part of a connection
        /// string, e.g. "ConnectionStrings:DefaultConnection#Password".
        /// </summary>
        public static readonly IReadOnlyList<Entry> All = new Entry[]
        {
            new("App:LinkEncryptionKey", "0bcc332b846a7b57483698e53dd9318de15f7e646d00462eb57dd01ee0153d71"),
            new("ConnectionStrings:DefaultConnection#Password", "57154561736068307a9701e4c906413ad398581ef31ae6cd32d890c9f79674f4"),
            new("Jwt:Key", "385c6832252dd1565fc889969307e62946f4c0006991e9f337dc6f5974bd5955"),
            new("MetaWhatsApp:AccessToken", "81051ee897c5aa700b1af7cdda989e5bce3551a1a1cef3b23ad4b347f4403e32"),
            new("MetaWhatsApp:VerifyToken", "7c732c55a39f7697fbf98e1257457a8a137b30d341b8460b83255945358b5ad0"),
            new("Msg91:AuthKey", "c8fcd5b0296e8c754df85d52811735ebb579a129d54433bbdd8ae9072d4f2326"),
            new("Ozonetel:ApiKey", "bc003afa0731b0d4db0b3c1c9d4fb0980c96a821e2489f7769ed1b88f34e4869"),
            new("Ozonetel:UserName", "a8ac915c999a32c9da9c5fac78848ceb3a3607a6c175398a94152fbd6f18dcf1"),
            new("OzonetelWhatsApp:ApiKey", "90edff35f3c9a532822703d2e452d82fd4fc5232af5e101b1df079a7b3b05a6e"),
            new("OzonetelWhatsApp:KookooId", "9476e6b5560de39ae7ec8645610d990dda8437ad70541316e7d325b154fee534"),
            new("Twilio:AccountSid", "0023ab7e24ce3297e113466fe30ef666ce198475724a7d045f5db510a51beb2f"),
            new("Twilio:AuthToken", "71331b537c70048e39851b3838d2294896b3412476c71d16ec98c509139f1d20"),
        };
    }
}
