using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using SIDH_Api.Entities;

namespace SIDH_Api.Helpers
{
    /// <summary>
    /// The tamper-evidence for consent records. Each row carries a SHA-256 over its own content plus the hash of the
    /// same person's previous row. Changing any field, forging a row, or removing one from the middle makes the
    /// chain fail to verify. (It cannot, by itself, show that the very last row was removed; the append-only trigger
    /// and the audit trail cover that.)
    /// </summary>
    public static class ConsentChain
    {
        public const string Given = "Given";
        public const string Withdrawn = "Withdrawn";

        public static string ComputeHash(ConsentRecord r) => ComputeHash(
            r.PrevHash, r.ReferenceId, r.CampaignId, r.FormId, r.ResponseId, r.Event, r.Purpose, r.NoticeVersion, r.Method, r.Channel, r.RecordedAt);

        public static string ComputeHash(
            string? prevHash, string referenceId, int? campaignId, int? formId, long? responseId, string @event,
            string purpose, string? noticeVersion, string method, string? channel, DateTime recordedAt)
        {
            // A fixed field order, a separator that cannot occur in the data, and the exact 100-nanosecond tick count the
            // database stores. Ticks, not a formatted date: the database hands the time back without the "UTC" marker it was
            // written with, so any text format that includes the marker would hash differently after a round trip.
            string canonical = string.Join('\u001f', new[]
            {
                prevHash ?? string.Empty,
                referenceId,
                campaignId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                formId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                responseId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                @event,
                purpose,
                noticeVersion ?? string.Empty,
                method,
                channel ?? string.Empty,
                recordedAt.Ticks.ToString(CultureInfo.InvariantCulture),
            });

            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        }

        public sealed record Verification(bool Valid, IReadOnlyList<string> Problems);

        /// <summary>Checks one person's events (in the order they were recorded).</summary>
        public static Verification Verify(IReadOnlyList<ConsentRecord> eventsInOrder)
        {
            var problems = new List<string>();
            var seenHashes = new HashSet<string>(StringComparer.Ordinal);

            foreach (ConsentRecord r in eventsInOrder)
            {
                if (!string.Equals(ComputeHash(r), r.RowHash, StringComparison.Ordinal))
                {
                    problems.Add($"Event {r.ConsentId}: its content does not match its recorded hash (it was changed).");
                }

                if (r.PrevHash is not null && !seenHashes.Contains(r.PrevHash))
                {
                    problems.Add($"Event {r.ConsentId}: it points to an earlier event that is not there (one was removed).");
                }

                seenHashes.Add(r.RowHash);
            }

            return new Verification(problems.Count == 0, problems);
        }
    }
}
