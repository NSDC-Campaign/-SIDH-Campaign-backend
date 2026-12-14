namespace SIDH_Api.Entities;

/// <summary>
/// One candidate in one batch, copied from the NSDC PMKVY Certified Candidates API by the quarterly sync (see
/// NsdcSyncService). The app reads candidates from here when Sidh:Source is "Nsdc". The name and phone number are kept
/// only encrypted (CandidateDataProtector); every other value is stored as the API sent it, as text.
/// </summary>
public partial class NsdcCandidate
{
    public long Id { get; set; }

    /// <summary>The scheme the record was fetched under ("SP" or "STT").</summary>
    public string Scheme { get; set; } = null!;

    public string CandidateId { get; set; } = null!;

    /// <summary>The batch; empty text when the API sent none.</summary>
    public string BatchId { get; set; } = null!;

    public string? SchemeName { get; set; }
    public string? SubSchemeName { get; set; }
    public string? TrainingType { get; set; }
    public string? TcId { get; set; }
    public string? TcName { get; set; }
    public string? TpId { get; set; }
    public string? TpName { get; set; }
    public string? TcState { get; set; }
    public string? TcDistrict { get; set; }
    public string? QpCode { get; set; }
    public string? SectorName { get; set; }
    public string? JobRole { get; set; }
    public string? TrackBatch { get; set; }
    public string? BatchStartDate { get; set; }
    public string? BatchEndDate { get; set; }
    public string? FirstCertifiedDate { get; set; }
    public string? CanState { get; set; }
    public string? CanStateId { get; set; }
    public string? Gender { get; set; }

    /// <summary>The candidate's name, encrypted.</summary>
    public string? NameEncrypted { get; set; }

    /// <summary>The phone number as the API sent it, encrypted.</summary>
    public string? PhoneEncrypted { get; set; }

    /// <summary>Keyed fingerprint of every value, to tell whether the record changed since the last sync.</summary>
    public byte[] Fingerprint { get; set; } = null!;

    public DateTime FirstSeenAt { get; set; }

    public DateTime LastSeenAt { get; set; }

    public DateTime LastChangedAt { get; set; }

    /// <summary>The sync run that last received this record.</summary>
    public int LastSeenRunId { get; set; }

    /// <summary>True when the last complete sync of its scheme did not return this record.</summary>
    public bool IsMissing { get; set; }
}
