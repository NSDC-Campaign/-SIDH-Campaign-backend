using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class Setting
{
    public int SettingId { get; set; }

    public string? SettingKey { get; set; }

    public string? SettingValue { get; set; }

    public string? Description { get; set; }
}
