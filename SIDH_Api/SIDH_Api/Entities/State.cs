using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>A geographic state and the language used to communicate with its candidates.</summary>
public partial class State
{
    public int StateId { get; set; }

    public string StateName { get; set; } = null!;

    /// <summary>Language code used for this state's candidates (e.g. "en", "hi", "mr", "pa").</summary>
    public string? LanguageCode { get; set; }

    public bool IsActive { get; set; }
}
