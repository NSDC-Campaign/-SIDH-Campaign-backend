using System.ComponentModel.DataAnnotations;
using SIDH_Api.Helpers;

namespace SIDH_Api.DTOs.Forms
{
    /// <summary>A candidate's form submission — the secure token plus a flat name→value map.</summary>
    public class SubmitFormRequest
    {
        // An encoded link payload is ~200 characters; a classic recipient token is
        // 200 at most. Anything longer was not issued by this application.
        [Required]
        [StringLength(500, MinimumLength = 1)]
        public string Token { get; set; } = null!;

        /// <summary>
        /// Serialized control values keyed by control name.
        ///
        /// Bounded because this endpoint is anonymous and every entry becomes a
        /// FormResponseDetail row — an unbounded map turns one request into
        /// arbitrarily many inserts. 200 fields is far above the clause 7
        /// instrument (25) and any form uploaded so far.
        /// </summary>
        [BoundedDictionary(maxEntries: 200, maxValueLength: 4000)]
        public Dictionary<string, string?> Values { get; set; } = new();

        /// <summary>
        /// How the interaction ended, from the answered option's data-end marker
        /// ("WrongContact", "TrainingNotConfirmed"). Omitted — or unrecognised —
        /// means the survey was answered in full and is stored as "Completed".
        /// </summary>
        [StringLength(40)]
        public string? Disposition { get; set; }

        /// <summary>
        /// Submission source marker from the URL ("agent" when a call-centre agent
        /// opened the agent variant of the link). Anything else → Candidate.
        /// </summary>
        [StringLength(20)]
        public string? Source { get; set; }

        /// <summary>The dialer's agent identifier, when the agent link carried one.</summary>
        [StringLength(100)]
        public string? AgentId { get; set; }

        /// <summary>The dialer's call id, when the agent link carried one.</summary>
        [StringLength(100)]
        public string? CallId { get; set; }

        /// <summary>
        /// Language the form was actually filled in — the candidate (or agent) can
        /// switch it while answering, so this may differ from the language the
        /// original message was sent in.
        /// </summary>
        [StringLength(10)]
        public string? Language { get; set; }

        /// <summary>
        /// True when the person agreed (their own checkbox, or, on an agent call, the agent confirming the candidate
        /// was told and agreed). Recorded as a consent event. Refused when absent once Consent:Enforce is on.
        /// </summary>
        public bool ConsentGiven { get; set; }

        /// <summary>The version of the privacy notice that was shown (from the notice file). Stored with the consent.</summary>
        [StringLength(30)]
        public string? NoticeVersion { get; set; }
    }
}
