using SIDH_Api.Helpers;

namespace SIDH_Api.Services.Providers.Ivrs
{
    /// <summary>An outbound call handed to an IVRS/voice gateway.</summary>
    public sealed class IvrsProviderCall
    {
        public required string MobileNumber { get; init; }

        public string? ReferenceId { get; init; }

        public string? Token { get; init; }
    }

    /// <summary>The outcome of initiating a call.</summary>
    public sealed class IvrsProviderResult
    {
        public bool Success { get; init; }

        public string? CallId { get; init; }

        public string Status { get; init; } = IvrsCallStatus.Pending;

        public string? ErrorMessage { get; init; }

        public static IvrsProviderResult Initiated(string callId) => new()
        {
            Success = true,
            CallId = callId,
            Status = IvrsCallStatus.Ringing,
        };

        public static IvrsProviderResult Rejected(string error) => new()
        {
            Success = false,
            Status = IvrsCallStatus.Failed,
            ErrorMessage = error,
        };
    }

    /// <summary>A provider's view of a previously initiated call.</summary>
    public sealed class IvrsProviderStatusResult
    {
        public string Status { get; init; } = IvrsCallStatus.Pending;

        public int? DurationSeconds { get; init; }

        public string? RecordingUrl { get; init; }

        public DateTime? StartedOn { get; init; }

        public DateTime? EndedOn { get; init; }

        public string? ErrorMessage { get; init; }
    }
}
