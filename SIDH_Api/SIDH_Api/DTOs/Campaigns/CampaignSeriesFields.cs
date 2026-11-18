using System.ComponentModel.DataAnnotations;

namespace SIDH_Api.DTOs.Campaigns
{
    /// <summary>
    /// The follow-up options shared by the create and update requests: which campaign
    /// this one follows up, who within that series it targets, and whether candidates
    /// new to SIDH since the series began are swept in.
    /// </summary>
    public interface ICampaignSeriesRequest
    {
        /// <summary>
        /// The campaign this one follows up. Null = a standalone campaign. Picking any
        /// campaign of a series is equivalent — the audience is resolved across the
        /// whole series, not as a delta against the campaign named here.
        /// </summary>
        int? SourceCampaignId { get; }

        /// <summary>All, NonResponders or Responders. Defaults to NonResponders when a source campaign is set.</summary>
        string? AudienceMode { get; }

        /// <summary>
        /// Include candidates that appeared in SIDH after the series began and so were
        /// never contacted by an earlier campaign. Ignored for standalone campaigns,
        /// which target their states in full regardless.
        /// </summary>
        bool IncludeNewCandidates { get; }
    }
}
