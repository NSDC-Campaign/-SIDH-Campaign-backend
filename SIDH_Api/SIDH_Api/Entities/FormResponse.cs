using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>
/// Header row for one form submission. The per-field values live in
/// <see cref="FormResponseDetails"/> so new forms need no schema changes.
/// </summary>
public partial class FormResponse
{
    public long ResponseId { get; set; }

    public int CampaignId { get; set; }

    public int? FormId { get; set; }

    public string ReferenceId { get; set; } = null!;

    public string? Token { get; set; }

    public DateTime SubmittedDate { get; set; }

    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    /// <summary>"Candidate" (self-service) or "OzonetelAgent" (agent-assisted). Null = legacy rows (Candidate).</summary>
    public string? SubmittedBy { get; set; }

    /// <summary>
    /// How the interaction ended: "Completed", or a terminal outcome such as
    /// "WrongContact" / "TrainingNotConfirmed" when the instrument closed the
    /// record early (agreement clause 7). Reporting counts only completed
    /// responses as responses. See <c>Helpers/ResponseDisposition.cs</c>.
    /// </summary>
    public string? Disposition { get; set; }

    /// <summary>
    /// Channel the form link was delivered on ("SMS" / "WhatsApp"), read from the
    /// encrypted link itself and so immune to later campaign edits. Falls back to
    /// the campaign's channel for links minted before this was carried.
    /// </summary>
    public string? Channel { get; set; }

    /// <summary>Agent identifier for agent-assisted submissions.</summary>
    public string? AgentId { get; set; }

    /// <summary>Call id (UCID) for agent-assisted submissions.</summary>
    public string? CallId { get; set; }

    /// <summary>
    /// Language the form was filled in (e.g. "en", "hi"). May differ from the
    /// language the original message was sent in — the form offers a switcher.
    /// </summary>
    public string? Language { get; set; }

    /// <summary>
    /// The candidate's state (States.StateId), resolved from SIDH at submission
    /// time so responses can be filtered by region. The id — not the name — is
    /// the unique key; names are only ever presentation. Coarse geography only.
    /// </summary>
    public int? StateId { get; set; }

    /// <summary>The version of the privacy notice that was shown when this was submitted (Scripts/2026-10-21_ConsentRecords.sql).</summary>
    public string? NoticeVersion { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;

    public virtual Form? Form { get; set; }

    public virtual State? State { get; set; }

    public virtual ICollection<FormResponseDetail> FormResponseDetails { get; set; } = new List<FormResponseDetail>();
}
