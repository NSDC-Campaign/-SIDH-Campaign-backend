using System;
using System.Collections.Generic;

namespace SIDH_Api.Entities;

public partial class CommunicationProvider
{
    public int ProviderId { get; set; }

    public string ProviderName { get; set; } = null!;

    public string ProviderType { get; set; } = null!;

    public string? BaseUrl { get; set; }

    public string? ApiKey { get; set; }

    public string? ApiSecret { get; set; }

    public bool IsActive { get; set; }

    public DateTime CreatedDate { get; set; }
}
