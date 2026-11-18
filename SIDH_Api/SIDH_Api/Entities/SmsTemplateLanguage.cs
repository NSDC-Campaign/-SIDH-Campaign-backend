using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

/// <summary>One language variant of an SMS template (contains the {{variable}} body).</summary>
public partial class SmsTemplateLanguage
{
    public int TemplateLanguageId { get; set; }

    public int TemplateId { get; set; }

    /// <summary>Language code this variant is written in (e.g. "en", "hi").</summary>
    public string Language { get; set; } = null!;

    public string TemplateContent { get; set; } = null!;

    public bool IsActive { get; set; }

    public virtual SmsTemplateMaster Template { get; set; } = null!;
}
