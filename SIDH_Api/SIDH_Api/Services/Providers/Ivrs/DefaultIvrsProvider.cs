using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services.Providers.Ivrs
{
    /// <summary>
    /// Fallback IVRS provider used when no vendor-specific implementation matches
    /// the active configuration. It simulates a voice gateway (accepts the call,
    /// then reports a completed call with a duration and recording URL) so the
    /// pipeline is fully exercisable without a live account. Replace/extend by
    /// adding another <see cref="IIvrsProvider"/> whose <see cref="Name"/> matches
    /// the CommunicationProvider row and placing a real outbound call.
    /// </summary>
    public class DefaultIvrsProvider : IIvrsProvider
    {
        public const string ProviderName = "Default";

        private const int SimulatedDurationSeconds = 42;

        private readonly ILogger<DefaultIvrsProvider> _logger;

        public DefaultIvrsProvider(ILogger<DefaultIvrsProvider> logger)
        {
            _logger = logger;
        }

        public string Name => ProviderName;

        public Task<IvrsProviderResult> InitiateCallAsync(
            IvrsProviderCall call,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: POST an outbound-call request to configuration.BaseUrl
            // with the IVR flow, using configuration.ApiKey / configuration.ApiSecret.
            string callId = $"call-{Guid.NewGuid():N}";
            _logger.LogInformation(
                "Simulated IVRS call initiated (ref {ReferenceId}) via {Provider}; call id {CallId}.",
                call.ReferenceId, configuration?.ProviderName ?? Name, callId);

            return Task.FromResult(IvrsProviderResult.Initiated(callId));
        }

        public Task<IvrsProviderStatusResult> GetStatusAsync(
            string callId,
            CommunicationProvider? configuration,
            CancellationToken cancellationToken = default)
        {
            // Real implementation: query the gateway's call-detail-record API by id.
            DateTime now = DateTime.UtcNow;
            return Task.FromResult(new IvrsProviderStatusResult
            {
                Status = IvrsCallStatus.Completed,
                DurationSeconds = SimulatedDurationSeconds,
                RecordingUrl = $"https://recordings.local/{callId}.mp3",
                StartedOn = now.AddSeconds(-SimulatedDurationSeconds),
                EndedOn = now,
            });
        }
    }
}
