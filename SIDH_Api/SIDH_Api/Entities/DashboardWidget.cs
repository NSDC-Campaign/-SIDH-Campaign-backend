using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class DashboardWidget
{
    public int WidgetId { get; set; }

    public string? WidgetName { get; set; }

    public int? DisplayOrder { get; set; }

    public bool? IsActive { get; set; }
}
