using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>One submitted field value belonging to a <see cref="FormResponse"/> header.</summary>
public partial class FormResponseDetail
{
    public long FormResponseDetailId { get; set; }

    public long ResponseId { get; set; }

    public string FieldName { get; set; } = null!;

    public string? FieldValue { get; set; }

    public virtual FormResponse Response { get; set; } = null!;
}
