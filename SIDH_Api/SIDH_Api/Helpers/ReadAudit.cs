using System.Security.Claims;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// Audit entries for reads of personal data. Writes were audited from the start; the pages that
    /// show candidates' submitted answers and campaign recipients were not, so "who looked at this
    /// campaign's candidates" had no answer. One entry is written per page a user is shown.
    ///
    /// The detail says how much was shown (page, rows returned, rows matched) and which kind of
    /// narrowing was used. It never carries a search term or a filter value, because those are
    /// themselves often a name or a phone number. Same rule as the entity id: counts, not content.
    /// </summary>
    public static class ReadAudit
    {
        public const string ViewFormResponses = "ViewFormResponses";
        public const string ViewFormAnswers = "ViewFormAnswers";
        public const string ViewCampaignRecipients = "ViewCampaignRecipients";
        public const string ViewSkippedCandidates = "ViewSkippedCandidates";
        public const string ViewCandidates = "ViewCandidates";
        public const string ExportCandidates = "ExportCandidates";
        public const string ExportFormResponses = "ExportFormResponses";
        public const string ExportSkippedCandidates = "ExportSkippedCandidates";
        public const string ExportNumberFlags = "ExportNumberFlags";

        public static string Describe(int page, int returned, int total, int filterCount, bool searched)
        {
            string text = $"page {page}; {returned} of {total} rows";
            if (filterCount > 0)
            {
                text += $"; {filterCount} filter(s)";
            }

            return searched ? text + "; text search" : text;
        }

        /// <summary>
        /// Records the read. Uses no cancellation token on purpose: the data has already been handed
        /// to the user, and a browser closing the tab at that moment must not erase the record of it.
        /// </summary>
        public static Task RecordAsync(
            IAuditService audit, ClaimsPrincipal user, string action, string entityName, int entityId, string detail) =>
            audit.LogAsync(UserIdOf(user), action, entityName, entityId.ToString(), CancellationToken.None, detail);

        public static int? UserIdOf(ClaimsPrincipal user)
        {
            string? value = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? user.FindFirstValue("sub");
            return int.TryParse(value, out int id) ? id : null;
        }
    }
}
