using Microsoft.Extensions.Options;
using SIDH_Api.Integrations.Ozonetel;

namespace SIDH_Api.Integrations.Dialer
{
    /// <summary>Presents the existing Ozonetel client through the provider-neutral dialer interface. To be removed with Ozonetel.</summary>
    public class OzonetelDialerClient : IDialerClient
    {
        private readonly IOzonetelClient _client;
        private readonly OzonetelSettings _settings;

        public OzonetelDialerClient(IOzonetelClient client, IOptions<OzonetelSettings> settings)
        {
            _client = client;
            _settings = settings.Value;
        }

        public string ProviderName => DialerSettings.Ozonetel;

        public bool IsConfigured => _client.IsConfigured;

        public int BatchSize => _client.BatchSize;

        // Ozonetel documents at most 5 requests a minute.
        public TimeSpan MinimumGap => TimeSpan.FromSeconds(60d / (_settings.RequestsPerMinute > 0 ? _settings.RequestsPerMinute : 5));

        public string CampaignReferenceHelp => "the name of the outbound campaign created in the Ozonetel portal";

        public async Task<DialerUploadResult> UploadBatchAsync(DialerBatch batch, CancellationToken cancellationToken = default)
        {
            // Ozonetel's "Name" column carries the agent link, not the candidate's name (the person's name is not sent).
            List<OzonetelLead> leads = batch.Leads.Select(l => new OzonetelLead
            {
                ReferenceId = l.ReferenceId,
                PhoneNumber = l.PhoneNumber,
                Name = l.AgentUrl,
                CandidateUrl = l.CandidateUrl,
                AgentUrl = l.AgentUrl,
            }).ToList();

            OzonetelUploadResult result = await _client.UploadBatchAsync(batch.ProviderCampaign, leads, cancellationToken);

            return result.Success
                ? DialerUploadResult.Accepted(result.TransactionId, result.RowCount, completesLater: true)
                : DialerUploadResult.Rejected(result.ErrorMessage ?? "Ozonetel rejected the upload.", result.RowCount);
        }
    }
}
