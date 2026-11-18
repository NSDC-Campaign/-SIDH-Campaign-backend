using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class FormField
{
    public int FieldId { get; set; }

    public int FormId { get; set; }

    public string FieldName { get; set; } = null!;

    public string FieldType { get; set; } = null!;

    public bool IsRequired { get; set; }

    public virtual Form Form { get; set; } = null!;
}
