using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>An SMS template identity; its per-language content lives in <see cref="SmsTemplateLanguages"/>.</summary>
public partial class SmsTemplateMaster
{
    public int TemplateId { get; set; }

    public string TemplateName { get; set; } = null!;

    public bool IsActive { get; set; }

    public DateTime CreatedDate { get; set; }

    public int? CreatedBy { get; set; }

    /// <summary>MSG91 template (flow) id returned on registration; used as template_id when sending.</summary>
    public string? Msg91TemplateId { get; set; }

    /// <summary>DLT-approved template id (from the operator's DLT portal).</summary>
    public string? DltTemplateId { get; set; }

    /// <summary>Registered DLT sender / header id for this template.</summary>
    public string? SenderId { get; set; }

    /// <summary>MSG91 review status, e.g. "PENDING", "APPROVED", "REJECTED".</summary>
    public string? Msg91Status { get; set; }

    public virtual ICollection<SmsTemplateLanguage> SmsTemplateLanguages { get; set; } = new List<SmsTemplateLanguage>();
}
