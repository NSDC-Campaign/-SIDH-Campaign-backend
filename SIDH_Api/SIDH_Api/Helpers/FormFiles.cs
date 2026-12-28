namespace SIDH_Api.Helpers
{
    /// <summary>Where the HTML form templates are kept.</summary>
    public static class FormFiles
    {
        /// <summary>
        /// Development (running on localhost): the configured local directory, if one is set. Production always uses
        /// wwwroot/forms. An absolute path is used as-is; a relative path (e.g. "..\\form-templates") resolves against
        /// the project root, so it points at the parent directory whatever the process's working directory is.
        /// </summary>
        public static string DirectoryOf(IWebHostEnvironment env, FormStorageSettings storage)
        {
            if (env.IsDevelopment() && !string.IsNullOrWhiteSpace(storage.DevelopmentPath))
            {
                string configured = storage.DevelopmentPath;
                return Path.GetFullPath(Path.IsPathRooted(configured)
                    ? configured
                    : Path.Combine(env.ContentRootPath, configured));
            }

            string webRoot = string.IsNullOrWhiteSpace(env.WebRootPath)
                ? Path.Combine(env.ContentRootPath, "wwwroot")
                : env.WebRootPath;
            return Path.GetFullPath(Path.Combine(webRoot, "forms"));
        }
    }
}
