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

    /// <summary>
    /// The gateway's name for the DLT-approved template of this language (Tata Tele sends templates by name). Each
    /// language is a separate DLT template, so each variant carries its own name (Scripts/2026-12-03_SmsTemplateProviderName.sql).
    /// </summary>
    public string? ProviderTemplateName { get; set; }

    /// <summary>DLT template ID of this language. An SMS campaign can be sent only in a language that has one (Scripts/2026-12-23_BulkSmsFiles.sql).</summary>
    public string? DltTemplateId { get; set; }

    public virtual SmsTemplateMaster Template { get; set; } = null!;
}
