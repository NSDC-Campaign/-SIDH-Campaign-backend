using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class Form
{
    public int FormId { get; set; }

    public string FormName { get; set; } = null!;

    public string? Description { get; set; }

    public string? Version { get; set; }

    /// <summary>File name of the HTML template stored under wwwroot/forms. The HTML is never stored in the database.</summary>
    public string? HtmlFile { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedDate { get; set; }

    public int? CreatedBy { get; set; }

    public virtual ICollection<FormField> FormFields { get; set; } = new List<FormField>();
}
