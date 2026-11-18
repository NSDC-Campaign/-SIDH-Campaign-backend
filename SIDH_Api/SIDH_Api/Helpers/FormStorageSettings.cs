namespace SIDH_Api.Helpers
{
    /// <summary>Configuration for where uploaded form templates are stored (bound from "Forms").</summary>
    public class FormStorageSettings
    {
        /// <summary>
        /// In the Development environment only, store and serve form templates from
        /// this absolute local path. Ignored in Production, where wwwroot/forms is
        /// always used.
        /// </summary>
        public string? DevelopmentPath { get; set; }
    }
}
