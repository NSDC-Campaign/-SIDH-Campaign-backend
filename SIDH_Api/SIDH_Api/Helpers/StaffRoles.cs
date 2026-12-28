namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The roles offered on the Users page, what each one is for, and who may hand them out. What a role may DO is
    /// decided elsewhere (<see cref="AccessPolicies"/> and the lists under Authorization:Roles in appsettings.json).
    ///
    /// Agent and API User exist in the database but are not offered: nothing in this app needs them to sign in.
    /// </summary>
    public static class StaffRoles
    {
        public const string Admin = "Admin";
        public const string CampaignManager = "Campaign Manager";
        public const string Supervisor = "Supervisor";
        public const string Auditor = "Auditor";

        public sealed record Option(string Name, string Description);

        /// <summary>Everyone but the super-admin hands out only these: roles that cannot manage users themselves.</summary>
        private static readonly Option[] Basic =
        {
            new(CampaignManager, "Can create, change, delete and send campaigns, and download lists."),
            new(Supervisor, "Can view everything and download lists. Cannot change or send anything."),
            new(Auditor, "Can only view. Cannot change, send or download anything."),
        };

        /// <summary>The roles this user may give to someone else.</summary>
        public static IReadOnlyList<Option> AssignableBy(IEnumerable<string> actorRoles, string superRole)
        {
            if (!Holds(actorRoles, superRole))
            {
                return Basic;
            }

            return new[]
            {
                new Option(superRole, "Can do everything, including managing all users and the privacy tools."),
                new Option(Admin, "Can do everything except the privacy tools. Can manage users, but not other Admins."),
            }.Concat(Basic).ToArray();
        }

        /// <summary>The super-admin manages everyone; an Admin manages everyone but super-admins and other Admins.</summary>
        public static bool CanManage(IEnumerable<string> actorRoles, IReadOnlyCollection<string> targetRoles, string superRole) =>
            Holds(actorRoles, superRole) || (!Holds(targetRoles, superRole) && !Holds(targetRoles, Admin));

        public static bool Holds(IEnumerable<string> roles, string role) =>
            roles.Any(r => string.Equals(r, role, StringComparison.OrdinalIgnoreCase));
    }
}
