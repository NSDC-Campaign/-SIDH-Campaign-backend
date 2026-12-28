using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.Entities;
using SIDH_Api.Integrations.Sidh;

namespace SIDH_Api.Interfaces
{
    /// <summary>One language of a campaign: the approved template and its variables in order.</summary>
    /// <param name="Content">The template's own text, with its {{variables}}.</param>
    public sealed record SmsFileText(BulkSmsTemplate Template, string TemplateName, string Content, IReadOnlyList<string> Variables);

    /// <summary>What a campaign's files are built from: the gateway and one text per language. A file has one language.</summary>
    public sealed record SmsFilePlan(IBulkSmsProvider Provider, IReadOnlyList<SmsFileText> Texts, IReadOnlyDictionary<string, string?> StateLanguages);

    /// <summary>
    /// <c>ByFile</c> is false when the active gateway takes single messages only. Otherwise there is either a plan or a
    /// problem, in plain words, that has to be put right before the campaign can be sent.
    /// </summary>
    public sealed record SmsFilePlanResult(bool ByFile, SmsFilePlan? Plan, string? Problem);

    /// <param name="Languages">How many languages the campaign is sent in; each needs its own files.</param>
    /// <param name="Planned">How many files the whole send takes, once its people have been grouped; null before that.</param>
    /// <param name="LanguageNames">"hi" to "Hindi".</param>
    public sealed record SmsFileProgress(
        IReadOnlyList<CampaignSmsFile> Files, int? PeoplePerFile, int Languages = 1, IReadOnlyDictionary<string, string>? LanguageNames = null,
        int? Planned = null);

    public enum SmsFileRunEnd
    {
        /// <summary>Everyone was handled.</summary>
        Done,

        /// <summary>Paused, stopped, taken over or the server is shutting down: nothing more to do here.</summary>
        LetGo,

        /// <summary>Must stop until someone looks at it (see the reason).</summary>
        Halted,
    }

    /// <summary>
    /// Sending a campaign's SMS as Excel files. One file is prepared at a time, in memory; the people in it are saved
    /// just before the upload, so a file whose answer never came is known and is never sent again by itself.
    /// </summary>
    public interface ICampaignSmsFileService
    {
        Task<SmsFilePlanResult> PlanAsync(Campaign campaign, CancellationToken cancellationToken = default);

        /// <summary>What the send dialog shows before anything is sent: the message in each language, and any problem.</summary>
        Task<ServiceResult<CampaignSmsCheckResponse>> CheckAsync(int campaignId, CancellationToken cancellationToken = default);

        /// <summary>The files these people would be sent in, in order. SendAsync builds the same ones.</summary>
        Task<CampaignSmsCountResponse> CountAsync(SmsFilePlan plan, IReadOnlyList<SidhCandidate> people, CancellationToken cancellationToken = default);

        /// <summary>
        /// Clears up after an earlier attempt at this run: half-built files are dropped, and uploads without an answer
        /// become Unconfirmed. Returns why the run cannot go on, or null.
        /// </summary>
        Task<string?> RecoverAsync(int runId, CancellationToken cancellationToken = default);

        /// <summary>Why this campaign cannot start or resume a send because of an earlier file, or null.</summary>
        Task<string?> BlockedByFileAsync(int campaignId, CancellationToken cancellationToken = default);

        Task<(SmsFileRunEnd End, string? Reason)> SendAsync(
            CampaignRun run, Campaign campaign, SmsFilePlan plan, ExecuteCampaignRequest request, List<string> queue,
            string owner, CancellationToken stoppingToken);

        /// <summary>A run's files, for its progress card, and how many people the gateway takes in one (null: not by file).</summary>
        Task<SmsFileProgress> GetProgressAsync(int runId, CancellationToken cancellationToken = default);

        /// <summary>
        /// The operator's answer for an Unconfirmed file, after checking the Tata Tele portal: it was sent, or it was not
        /// and its people must be sent to again.
        /// </summary>
        Task<ServiceResult<string>> ResolveAsync(
            int campaignId, int runId, int fileId, bool wasSent, int userId, CancellationToken cancellationToken = default);

        /// <summary>Sends the campaign's own message, with a working form link, to one number. The number is not saved.</summary>
        Task<ServiceResult<string>> SendTestAsync(int campaignId, string? mobileNumber, string? language, int userId, CancellationToken cancellationToken = default);
    }
}
