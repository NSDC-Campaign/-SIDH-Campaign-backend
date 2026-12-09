namespace SIDH_Api.Entities;

/// <summary>
/// One candidate row loaded from a file the client supplied (Excel or CSV), used instead of the SIDH API when
/// Sidh:Source is "Database". The columns carry the NSDC API's own field names, so a file with the same headers maps
/// straight across, and every value is text: an import never fails on a type, and the app cleans the values when it
/// reads them (see DatabaseCandidateService). Rows are only read by the app, never written by it.
/// </summary>
public partial class CandidateImport
{
    public long Id { get; set; }

    public string? SchemeName { get; set; }

    public string? SubSchemeName { get; set; }

    public string? TrainingType { get; set; }

    public string? TcId { get; set; }

    public string? TpId { get; set; }

    public string? TpName { get; set; }

    public string? TcName { get; set; }

    public string? TcState { get; set; }

    public string? TcDistrict { get; set; }

    /// <summary>Training completion date, as text.</summary>
    public string? TcCDate { get; set; }

    public string? QpCode { get; set; }

    public string? SectorName { get; set; }

    public string? JobRole { get; set; }

    public string? BatchId { get; set; }

    public string? TrackBatch { get; set; }

    public string? BatchStartDate { get; set; }

    public string? BatchEndDate { get; set; }

    public string? FirstCertifiedDate { get; set; }

    public string? CandidateId { get; set; }

    public string? CandidateName { get; set; }

    public string? CandidateState { get; set; }

    public string? Gender { get; set; }

    public string? Phone { get; set; }

    /// <summary>The "Preferred Language" column of the client's Excel file, as written there (a name, a code or native script).</summary>
    public string? PreferredLanguage { get; set; }

    public DateTime ImportedAt { get; set; }
}
