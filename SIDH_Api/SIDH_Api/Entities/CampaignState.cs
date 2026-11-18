using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>Join row: a state targeted by a campaign (a campaign can target many states).</summary>
public partial class CampaignState
{
    public int CampaignId { get; set; }

    public int StateId { get; set; }

    public virtual Campaign Campaign { get; set; } = null!;

    public virtual State State { get; set; } = null!;
}
