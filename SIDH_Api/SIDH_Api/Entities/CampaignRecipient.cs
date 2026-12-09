using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class CampaignRecipient
{
    public long CampaignRecipientId { get; set; }

    public int CampaignId { get; set; }

    public string ReferenceId { get; set; } = null!;

    public string Token { get; set; } = null!;

    /// <summary>Language the candidate's message was sent in (used to localise the form).</summary>
    public string? Language { get; set; }

    /// <summary>
    /// The encoded form-link value actually handed out for this candidate (dialer or message),
    /// as produced by <c>IFormLinkProtector.Protect</c>. The public URL is composed
    /// at read time as {App:PublicBaseUrl}/form/{FormLinkCode}, the same full link the
    /// dialer and the messages carry, so the code is all that needs keeping.
    ///
    /// It must be stored, not recomputed: Protect() uses a fresh random nonce per
    /// call, so re-minting yields a different (equally valid) string that is NOT
    /// the link the candidate holds. Null for recipients created before this was
    /// recorded, and for campaigns sent directly — those carry <see cref="Token"/>.
    /// </summary>
    public string? FormLinkCode { get; set; }

    public string? DeliveryStatus { get; set; }

    public bool FormSubmitted { get; set; }

    public DateTime? SentDate { get; set; }

    public DateTime? DeliveredDate { get; set; }

    public DateTime? SubmittedDate { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;
}
