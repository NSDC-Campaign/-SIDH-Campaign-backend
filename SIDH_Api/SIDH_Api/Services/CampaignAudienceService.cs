using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.Campaigns;
using SIDH_Api.DTOs.NumberFlags;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Integrations.Sidh;
using SIDH_Api.Interfaces;

namespace SIDH_Api.Services
{
    /// <summary>
    /// The one place a campaign's audience is worked out. Both the review step and
    /// the actual send — on every channel — call this, so the operator never
    /// reviews one list and contacts another.
    /// </summary>
    public class CampaignAudienceService : ICampaignAudienceService
    {
        /// <summary>Names returned per group by a summary preview (the counts are always complete).</summary>
        private const int SummaryListLimit = 100;

        private readonly SidhContext _db;
        private readonly ISidhCandidateService _sidh;
        private readonly IStateService _states;
        private readonly ISuppressionService _suppressions;
        private readonly INumberFlagService _flags;
        private readonly IMemoryCache _cache;
        private readonly ILogger<CampaignAudienceService> _logger;

        /// <summary>How long the review's "didn't respond" group is kept for paging and searching through it.</summary>
        private static readonly TimeSpan HeldBackCacheTime = TimeSpan.FromMinutes(1);

        public CampaignAudienceService(
            SidhContext db,
            ISidhCandidateService sidh,
            IStateService states,
            ISuppressionService suppressions,
            INumberFlagService flags,
            IMemoryCache cache,
            ILogger<CampaignAudienceService> logger)
        {
            _db = db;
            _sidh = sidh;
            _states = states;
            _suppressions = suppressions;
            _flags = flags;
            _cache = cache;
            _logger = logger;
        }

        public async Task<ResolvedAudience> ResolveAsync(
            Campaign campaign, CampaignAudienceRequest request, CancellationToken cancellationToken = default)
        {
            Resolved resolved = await ResolveCoreAsync(campaign, request.ReferenceIds, cancellationToken);

            // Non-responders from an earlier campaign are held back unless the
            // operator ticked them back in on the review step.
            var optedIn = Clean(request.IncludePendingReferenceIds);

            // Candidates this campaign already reached are held back too, so a
            // second click cannot quietly contact the same people again.
            var resendOptedIn = Clean(request.IncludeAlreadyPushedReferenceIds);

            // Candidates whose number is flagged as wrong are held back too: their link would reach a stranger.
            var wrongNumberOptedIn = Clean(request.IncludeWrongNumberReferenceIds);

            var targets = new List<SidhCandidate>();
            var heldBackPending = new List<SidhCandidate>();
            var heldBackWrongNumber = new List<SidhCandidate>();
            int excludedAlreadySent = 0;
            foreach (SidhCandidate candidate in resolved.All)
            {
                // The preview lists each candidate in one group, wrong number first; the same order decides here, so
                // ticking a candidate back in from that group is what sends to them.
                if (resolved.WrongNumber.ContainsKey(candidate.ReferenceId))
                {
                    if (wrongNumberOptedIn.Contains(candidate.ReferenceId))
                    {
                        targets.Add(candidate);
                    }
                    else
                    {
                        heldBackWrongNumber.Add(candidate);
                    }

                    continue;
                }

                if (resolved.AlreadySent.ContainsKey(candidate.ReferenceId)
                    && !resendOptedIn.Contains(candidate.ReferenceId))
                {
                    excludedAlreadySent++;
                    continue;
                }

                // "Include all" lets the whole non-responder group through without listing it.
                if (resolved.Pending.ContainsKey(candidate.ReferenceId) && !request.IncludeAllPending && !optedIn.Contains(candidate.ReferenceId))
                {
                    heldBackPending.Add(candidate);
                    continue;
                }

                targets.Add(candidate);
            }

            return new ResolvedAudience
            {
                All = resolved.All,
                InStatesCount = resolved.InStatesCount,
                Pending = resolved.Pending,
                AlreadySent = resolved.AlreadySent,
                RespondedHere = resolved.RespondedHere,
                OptedOut = resolved.OptedOut,
                WrongNumber = resolved.WrongNumber,
                Series = resolved.Series,
                Targets = targets,
                ExcludedPending = heldBackPending.Count,
                ExcludedAlreadySent = excludedAlreadySent,
                ExcludedWrongNumber = heldBackWrongNumber.Count,
                OptedOutPeople = resolved.OptedOutPeople,
                HeldBackPending = heldBackPending,
                HeldBackWrongNumber = heldBackWrongNumber,
            };
        }

        public async Task<ServiceResult<CampaignCandidateCount>> GetCandidateCountAsync(int campaignId, CancellationToken cancellationToken = default)
        {
            bool exists = await _db.Campaigns.AsNoTracking().AnyAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (!exists)
            {
                return ServiceResult<CampaignCandidateCount>.Fail($"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            List<int> stateIds = await _db.CampaignStates.AsNoTracking()
                .Where(cs => cs.CampaignId == campaignId)
                .Select(cs => cs.StateId)
                .Distinct()
                .OrderBy(id => id)
                .ToListAsync(cancellationToken);

            // With target languages each candidate's language has to be worked out, so they are read rather than counted.
            List<string> languages = await _db.CampaignLanguages.AsNoTracking()
                .Where(cl => cl.CampaignId == campaignId)
                .Select(cl => cl.LanguageCode)
                .ToListAsync(cancellationToken);

            try
            {
                int count;
                if (languages.Count == 0)
                {
                    count = await _sidh.CountAsync(stateIds, cancellationToken);
                }
                else
                {
                    CampaignTargeting targeting = await CampaignTargeting.LoadAsync(_db, _states, campaignId, cancellationToken);
                    IReadOnlyList<SidhCandidate> candidates = stateIds.Count == 0
                        ? await _sidh.GetCandidatesAsync(cancellationToken)
                        : await _sidh.GetCandidatesInStatesAsync(stateIds, cancellationToken);
                    count = candidates.Count(targeting.Matches);
                }

                return ServiceResult<CampaignCandidateCount>.Ok(new CampaignCandidateCount { CampaignId = campaignId, StateIds = stateIds, InStates = count });
            }
            catch (CandidatesLoadingException ex)
            {
                // Just after a restart the candidate list is still being read: say so rather than "could not reach SIDH".
                return ServiceResult<CampaignCandidateCount>.Fail(ex.Message, StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _logger.LogError(ex, "SIDH candidate count failed for campaign {CampaignId}.", campaignId);
                return ServiceResult<CampaignCandidateCount>.Fail("Could not reach SIDH to count the candidates.", StatusCodes.Status502BadGateway);
            }
        }

        public async Task<ServiceResult<CampaignCandidatePage>> GetCandidatePageAsync(
            int campaignId, string? search, int page, int pageSize, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignCandidatePage>.Fail($"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            page = Math.Max(1, page);
            pageSize = Math.Clamp(pageSize, 1, 100);

            var timer = System.Diagnostics.Stopwatch.StartNew();
            Resolved resolved;
            try
            {
                // Without the earlier campaigns' non-responders: that is a read of every open row of every other
                // campaign, and the list needs it only for the rows it shows (below).
                resolved = await ResolveCoreAsync(campaign, null, cancellationToken, loadPending: false);
            }
            catch (CandidatesLoadingException ex)
            {
                // Just after a restart the candidate list is still being read: say so rather than "could not reach SIDH".
                return ServiceResult<CampaignCandidatePage>.Fail(ex.Message, StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while listing candidates of campaign {CampaignId}.", campaignId);
                return ServiceResult<CampaignCandidatePage>.Fail("Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            long audienceMs = timer.ElapsedMilliseconds;

            // Search by reference ID or name, within the campaign's audience only.
            string term = (search ?? string.Empty).Trim();
            IEnumerable<SidhCandidate> matching = term.Length == 0
                ? resolved.All
                : resolved.All.Where(c => c.ReferenceId.Contains(term, StringComparison.OrdinalIgnoreCase)
                                          || (c.FullName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
            List<SidhCandidate> found = matching.ToList();
            List<SidhCandidate> pageRows = found.Skip((page - 1) * pageSize).Take(pageSize).ToList();

            // Which of the rows shown are earlier non-responders. A follow-up campaign has none (its rule already chose).
            List<string> pageIds = pageRows.Select(c => c.ReferenceId).ToList();
            Dictionary<string, CampaignPendingInfo> pending = resolved.Series is null && pageIds.Count > 0
                ? await LoadPendingAsync(campaignId, pageIds, pageIds.ToHashSet(StringComparer.OrdinalIgnoreCase), cancellationToken)
                : resolved.Pending;

            if (timer.ElapsedMilliseconds > 2000)
            {
                _logger.LogInformation(
                    "Listing candidates of campaign {CampaignId} took {Ms} ms (audience {AudienceMs} ms, {Count} in the audience).",
                    campaignId, timer.ElapsedMilliseconds, audienceMs, resolved.All.Count);
            }

            var result = new CampaignCandidatePage
            {
                Total = found.Count,
                AudienceTotal = resolved.All.Count,
                Page = page,
                PageSize = pageSize,
                Items = pageRows
                    .Select(c => new CampaignCandidateRow
                    {
                        ReferenceId = c.ReferenceId,
                        Name = c.FullName,
                        // Masked here: the browser never receives a full number.
                        Phone = PiiMasking.MaskPhone(c.MobileNumber),
                        State = c.State,
                        HasPhone = !string.IsNullOrWhiteSpace(c.MobileNumber),
                        // The same order as the review: wrong number, already pushed, earlier non-responder, included.
                        Group = resolved.WrongNumber.ContainsKey(c.ReferenceId) ? "WrongNumber"
                            : resolved.AlreadySent.ContainsKey(c.ReferenceId) ? "AlreadyPushed"
                            : pending.ContainsKey(c.ReferenceId) ? "Pending"
                            : "Included",
                    })
                    .ToList(),
            };

            return ServiceResult<CampaignCandidatePage>.Ok(result);
        }

        public async Task<ServiceResult<HeldBackPage>> GetPendingPageAsync(
            int campaignId, HeldBackPageRequest request, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<HeldBackPage>.Fail($"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            int page = Math.Max(1, request.Page);
            int pageSize = Math.Clamp(request.PageSize, 1, 100);

            // Working the group out means resolving the whole audience, so it is kept for a minute: turning pages and
            // searching then cost nothing. The review asks afresh when it opens or its selection changes.
            List<string> narrowed = Clean(request.ReferenceIds).Order(StringComparer.OrdinalIgnoreCase).ToList();
            string cacheKey = $"audience:pending:{campaignId}:{SelectionKey(narrowed)}";
            if (request.Refresh || !_cache.TryGetValue(cacheKey, out List<PushCandidatePreview>? group) || group is null)
            {
                Resolved resolved;
                try
                {
                    resolved = await ResolveCoreAsync(campaign, narrowed.Count > 0 ? narrowed : null, cancellationToken);
                }
                catch (CandidatesLoadingException ex)
                {
                    // Just after a restart the candidate list is still being read: say so rather than "could not reach SIDH".
                    return ServiceResult<HeldBackPage>.Fail(ex.Message, StatusCodes.Status503ServiceUnavailable);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "SIDH candidate fetch failed while listing held-back candidates of campaign {CampaignId}.", campaignId);
                    return ServiceResult<HeldBackPage>.Fail("Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
                }

                group = PendingGroup(resolved);
                _cache.Set(cacheKey, group, HeldBackCacheTime);
            }

            string term = (request.Search ?? string.Empty).Trim();
            List<PushCandidatePreview> found = term.Length == 0
                ? group
                : group.Where(c => c.ReferenceId.Contains(term, StringComparison.OrdinalIgnoreCase)
                                   || (c.Name?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)).ToList();

            return ServiceResult<HeldBackPage>.Ok(new HeldBackPage
            {
                Total = found.Count,
                GroupTotal = group.Count,
                Page = page,
                PageSize = pageSize,
                Items = found.Skip((page - 1) * pageSize).Take(pageSize).ToList(),
            });
        }

        /// <summary>
        /// The "didn't respond to an earlier campaign" group, by the same precedence as the preview: a flagged number or
        /// an earlier push by THIS campaign puts a candidate in those groups instead.
        /// </summary>
        private static List<PushCandidatePreview> PendingGroup(Resolved resolved)
        {
            var group = new List<PushCandidatePreview>();
            foreach (SidhCandidate candidate in resolved.All)
            {
                if (resolved.WrongNumber.ContainsKey(candidate.ReferenceId)
                    || resolved.AlreadySent.ContainsKey(candidate.ReferenceId)
                    || !resolved.Pending.TryGetValue(candidate.ReferenceId, out CampaignPendingInfo? pending))
                {
                    continue;
                }

                group.Add(new PushCandidatePreview
                {
                    ReferenceId = candidate.ReferenceId,
                    Name = candidate.FullName,
                    State = candidate.State,
                    HasPhone = !string.IsNullOrWhiteSpace(candidate.MobileNumber),
                    PendingCampaignId = pending.CampaignId,
                    PendingCampaignName = pending.CampaignName,
                    PendingSentDate = pending.SentDate,
                });
            }

            return group;
        }

        /// <summary>A short, stable key for a picker selection ("all" for none), so each selection is kept apart.</summary>
        private static string SelectionKey(List<string> sortedIds)
        {
            if (sortedIds.Count == 0)
            {
                return "all";
            }

            byte[] hash = System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(string.Join('\n', sortedIds).ToUpperInvariant()));
            return Convert.ToHexString(hash, 0, 12);
        }

        public async Task<ServiceResult<CampaignPushPreview>> GetPreviewAsync(
            int campaignId, CampaignAudienceRequest request, CancellationToken cancellationToken = default)
        {
            Campaign? campaign = await _db.Campaigns.AsNoTracking()
                .FirstOrDefaultAsync(c => c.CampaignId == campaignId, cancellationToken);
            if (campaign is null)
            {
                return ServiceResult<CampaignPushPreview>.Fail(
                    $"Campaign {campaignId} was not found.", StatusCodes.Status404NotFound);
            }

            Resolved resolved;
            try
            {
                resolved = await ResolveCoreAsync(campaign, request.ReferenceIds, cancellationToken);
            }
            catch (CandidatesLoadingException ex)
            {
                // Just after a restart the candidate list is still being read: say so rather than "could not reach SIDH".
                return ServiceResult<CampaignPushPreview>.Fail(ex.Message, StatusCodes.Status503ServiceUnavailable);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while previewing the audience of campaign {CampaignId}.", campaignId);
                return ServiceResult<CampaignPushPreview>.Fail(
                    "Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            var preview = new CampaignPushPreview
            {
                CampaignId = campaignId,
                DialerCampaignName = campaign.DialerCampaignName,
                TotalInStates = resolved.InStatesCount,
                TotalInAudience = resolved.All.Count,
                Series = resolved.Series,
                ExcludedResponded = resolved.RespondedHere,
                ExcludedOptedOut = resolved.OptedOut,
            };

            // A summary keeps the counts complete but returns only the first few names of each group.
            bool Keep(List<PushCandidatePreview> list) => !request.Summary || list.Count < SummaryListLimit;

            foreach (SidhCandidate candidate in resolved.All)
            {
                var item = new PushCandidatePreview
                {
                    ReferenceId = candidate.ReferenceId,
                    Name = candidate.FullName,
                    State = candidate.State,
                    HasPhone = !string.IsNullOrWhiteSpace(candidate.MobileNumber),
                };

                // A wrong number comes first: sending would reach someone else, which matters more than anything below.
                // Then already contacted by THIS campaign: it is the more specific fact, and the one the operator needs
                // to see next.
                if (resolved.WrongNumber.TryGetValue(candidate.ReferenceId, out NumberFlagInfo? flag))
                {
                    preview.ExcludedWrongNumberCount++;
                    if (Keep(preview.ExcludedWrongNumber))
                    {
                        item.WrongNumberReason = flag.Reason;
                        item.WrongNumberFlaggedDate = flag.FlaggedDate;
                        preview.ExcludedWrongNumber.Add(item);
                    }
                }
                else if (resolved.AlreadySent.TryGetValue(candidate.ReferenceId, out DateTime? sentDate))
                {
                    preview.ExcludedAlreadyPushedCount++;
                    if (Keep(preview.ExcludedAlreadyPushed))
                    {
                        item.PushedDate = sentDate;
                        preview.ExcludedAlreadyPushed.Add(item);
                    }
                }
                else if (resolved.Pending.TryGetValue(candidate.ReferenceId, out CampaignPendingInfo? pending))
                {
                    preview.ExcludedPendingCount++;
                    if (Keep(preview.ExcludedPending))
                    {
                        item.PendingCampaignId = pending.CampaignId;
                        item.PendingCampaignName = pending.CampaignName;
                        item.PendingSentDate = pending.SentDate;
                        preview.ExcludedPending.Add(item);
                    }
                }
                else
                {
                    preview.IncludedCount++;
                    if (Keep(preview.Included))
                    {
                        preview.Included.Add(item);
                    }
                }
            }

            preview.ListsTruncated = preview.Included.Count < preview.IncludedCount
                || preview.ExcludedPending.Count < preview.ExcludedPendingCount
                || preview.ExcludedAlreadyPushed.Count < preview.ExcludedAlreadyPushedCount
                || preview.ExcludedWrongNumber.Count < preview.ExcludedWrongNumberCount;

            return ServiceResult<CampaignPushPreview>.Ok(preview);
        }

        // ------------------------------------------------------------ resolution

        /// <summary>One campaign of a follow-up series, for the funnel breakdown.</summary>
        private sealed record SeriesCampaign(int CampaignId, string CampaignName, string Channel);

        /// <summary>The audience before opt-ins: what the preview shows and the send starts from.</summary>
        private sealed class Resolved
        {
            public List<SidhCandidate> All { get; init; } = new();

            public int InStatesCount { get; init; }

            public Dictionary<string, CampaignPendingInfo> Pending { get; init; } = new(StringComparer.OrdinalIgnoreCase);

            public Dictionary<string, DateTime?> AlreadySent { get; init; } = new(StringComparer.OrdinalIgnoreCase);

            public int RespondedHere { get; init; }

            public int OptedOut { get; init; }

            /// <summary>Opted-out people who would otherwise be in this audience (same series rule and manual pick).</summary>
            public List<SidhCandidate> OptedOutPeople { get; init; } = new();

            public Dictionary<string, NumberFlagInfo> WrongNumber { get; init; } = new(StringComparer.OrdinalIgnoreCase);

            public CampaignSeriesSummary? Series { get; init; }
        }

        /// <summary>
        /// Resolves SIDH candidates for the campaign's target states (optionally
        /// narrowed to a manual pick), applies the follow-up rule when the campaign
        /// has one, and otherwise flags those who were sent an earlier campaign's
        /// form but never submitted it.
        /// </summary>
        private async Task<Resolved> ResolveCoreAsync(
            Campaign campaign, List<string>? referenceIds, CancellationToken cancellationToken, bool loadPending = true)
        {
            int campaignId = campaign.CampaignId;

            // The campaign's target states and languages. State matching is id-based: the candidate's state name is
            // resolved to its id at this boundary where the source gives none. A candidate's language is their preferred
            // language, else their state's.
            CampaignTargeting targeting = await CampaignTargeting.LoadAsync(_db, _states, campaignId, cancellationToken);
            HashSet<int> targetStateIds = targeting.StateIds;

            // Only the campaign's own states are read from SIDH (its state filter), unless the campaign follows up an
            // earlier one: that counts who is no longer in SIDH at all, which needs everyone. With the whole list already
            // held (the background refresh), the states are picked from it with no request at all.
            bool needsEveryone = targetStateIds.Count == 0
                || Helpers.CampaignAudience.IsSeriesFilter(campaign.AudienceMode ?? Helpers.CampaignAudience.All);
            IReadOnlyList<SidhCandidate> allCandidates = needsEveryone
                ? await _sidh.GetCandidatesAsync(cancellationToken)
                : await _sidh.GetCandidatesInStatesAsync(targetStateIds, cancellationToken);

            List<SidhCandidate> inStates = allCandidates.Where(targeting.Matches).ToList();

            IEnumerable<SidhCandidate> query = inStates;

            // --- What THIS campaign has already done. The recipient row is written
            // before anything leaves, so row-existence alone means "a link was
            // minted", not "the candidate was reached" — SentDate is what marks a
            // successful hand-over (an accepted dialer batch, an accepted WhatsApp
            // send), and rows from a failed one stay unstamped so they can be
            // contacted again without ceremony.
            var ownRows = await _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.CampaignId == campaignId)
                .Select(r => new { r.ReferenceId, r.FormSubmitted, r.SentDate })
                .ToListAsync(cancellationToken);

            var respondedHere = ownRows
                .Where(r => r.FormSubmitted)
                .Select(r => r.ReferenceId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var sentHere = ownRows
                .Where(r => !r.FormSubmitted && r.SentDate is not null)
                .GroupBy(r => r.ReferenceId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Max(r => r.SentDate), StringComparer.OrdinalIgnoreCase);

            // Someone who has already answered this campaign is never contacted by it
            // again — there is nothing left to ask them. Reaching responders on
            // purpose is what a follow-up campaign in Responders mode is for.
            int excludedResponded = inStates.Count(c => respondedHere.Contains(c.ReferenceId));
            query = query.Where(c => !respondedHere.Contains(c.ReferenceId));

            // Anyone who has asked not to be contacted on this campaign's channel is dropped here, ahead of
            // every other rule, so no option on the review screen (opt-in of non-responders or of people
            // already pushed) can bring them back. They are counted so the operator can see why.
            HashSet<string> optedOutIds = await _suppressions.GetSuppressedAsync(
                Helpers.SuppressionChannel.ForCampaign(campaign.Channel), cancellationToken);
            int excludedOptedOut = inStates.Count(c => optedOutIds.Contains(c.ReferenceId));
            query = query.Where(c => !optedOutIds.Contains(c.ReferenceId));

            // The series rule and the manual pick, kept so the opted-out people can be put through them too: only those
            // who would otherwise have been contacted count as skipped.
            Func<SidhCandidate, bool> inSeries = _ => true;
            Func<SidhCandidate, bool> inPick = _ => true;

            // --- Follow-up series. Who was contacted and who answered comes from
            // CampaignRecipients — rows frozen in our database when each campaign
            // went out — so the funnel is unaffected by SIDH's population changing
            // between campaigns. Only reachability is resolved live.
            CampaignSeriesSummary? series = null;
            string audienceMode = campaign.AudienceMode ?? Helpers.CampaignAudience.All;

            if (Helpers.CampaignAudience.IsSeriesFilter(audienceMode))
            {
                int rootId = campaign.RootCampaignId ?? campaignId;

                List<SeriesCampaign> seriesCampaigns = await _db.Campaigns.AsNoTracking()
                    .Where(c => c.RootCampaignId == rootId || c.CampaignId == rootId)
                    .OrderBy(c => c.CampaignId)
                    .Select(c => new SeriesCampaign(c.CampaignId, c.CampaignName, c.Channel))
                    .ToListAsync(cancellationToken);

                List<int> seriesIds = seriesCampaigns.Select(c => c.CampaignId).ToList();

                var seriesRows = await _db.CampaignRecipients.AsNoTracking()
                    .Where(r => seriesIds.Contains(r.CampaignId))
                    .Select(r => new { r.CampaignId, r.ReferenceId, r.FormSubmitted })
                    .ToListAsync(cancellationToken);

                var contacted = seriesRows
                    .Select(r => r.ReferenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);

                // Responded ANYWHERE in the series: someone who answers their original
                // SMS link a week after the WhatsApp campaign went out has responded,
                // even though it is the first campaign's row that flipped.
                var responded = seriesRows
                    .Where(r => r.FormSubmitted)
                    .Select(r => r.ReferenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);

                bool wantResponders = string.Equals(
                    audienceMode, Helpers.CampaignAudience.Responders, StringComparison.OrdinalIgnoreCase);

                inSeries = wantResponders
                    ? c => responded.Contains(c.ReferenceId)
                    : c => !responded.Contains(c.ReferenceId)
                           && (campaign.IncludeNewCandidates || contacted.Contains(c.ReferenceId));
                query = wantResponders
                    ? query.Where(c => responded.Contains(c.ReferenceId))
                    // Never answered anywhere in the series. Candidates the series has
                    // never contacted at all — new to SIDH since it began — join only
                    // when this campaign is set to sweep them in.
                    : query.Where(c => !responded.Contains(c.ReferenceId)
                                       && (campaign.IncludeNewCandidates || contacted.Contains(c.ReferenceId)));

                var liveReferenceIds = allCandidates
                    .Select(c => c.ReferenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);

                series = new CampaignSeriesSummary
                {
                    RootCampaignId = rootId,
                    RootCampaignName = seriesCampaigns.FirstOrDefault(c => c.CampaignId == rootId)?.CampaignName,
                    SourceCampaignId = campaign.SourceCampaignId,
                    SourceCampaignName = seriesCampaigns
                        .FirstOrDefault(c => c.CampaignId == campaign.SourceCampaignId)?.CampaignName,
                    AudienceMode = audienceMode,
                    IncludeNewCandidates = campaign.IncludeNewCandidates,
                    Contacted = contacted.Count,
                    Responded = responded.Count,
                    StillOpen = contacted.Count - responded.Count,
                    NewSinceSeriesStarted = inStates.Count(c => !contacted.Contains(c.ReferenceId)),
                    // Open candidates SIDH no longer returns at all — unreachable on
                    // every channel, so a shrinking total has a stated cause.
                    NoLongerInSidh = contacted.Count(r => !responded.Contains(r) && !liveReferenceIds.Contains(r)),
                    Steps = seriesCampaigns.Select(sc =>
                    {
                        var rows = seriesRows.Where(r => r.CampaignId == sc.CampaignId).ToList();
                        return new CampaignSeriesStep
                        {
                            CampaignId = sc.CampaignId,
                            CampaignName = sc.CampaignName,
                            Channel = sc.Channel,
                            Contacted = rows.Count,
                            Responded = rows.Count(r => r.FormSubmitted),
                            IsCurrent = sc.CampaignId == campaignId,
                        };
                    }).ToList(),
                };
            }

            if (referenceIds is { Count: > 0 })
            {
                var picked = Clean(referenceIds);
                inPick = c => picked.Contains(c.ReferenceId);
                query = query.Where(c => picked.Contains(c.ReferenceId));
            }

            // The whole audience: no cap here. Each send caps what it contacts in one go (a dialer push sends at most
            // a chunk per call, WhatsApp its own limit), and the preview caps the names it returns.
            List<SidhCandidate> targets = query.ToList();

            List<SidhCandidate> optedOutPeople = inStates
                .Where(c => optedOutIds.Contains(c.ReferenceId) && !respondedHere.Contains(c.ReferenceId) && inSeries(c) && inPick(c))
                .ToList();

            // Of those still in scope, which this campaign has already reached.
            var alreadySent = targets
                .Where(c => sentHere.ContainsKey(c.ReferenceId))
                .ToDictionary(c => c.ReferenceId, c => sentHere[c.ReferenceId], StringComparer.OrdinalIgnoreCase);

            // Of those, whose number an agent found to be wrong (for this campaign's channel, or for all).
            Dictionary<string, NumberFlagInfo> flagged = await _flags.GetFlaggedAsync(
                Helpers.SuppressionChannel.ForCampaign(campaign.Channel), cancellationToken);
            var wrongNumber = targets
                .Where(c => flagged.ContainsKey(c.ReferenceId))
                .ToDictionary(c => c.ReferenceId, c => flagged[c.ReferenceId], StringComparer.OrdinalIgnoreCase);

            // A campaign carrying an explicit follow-up rule has already stated who it
            // wants, so the implicit hold-back below steps aside — left in place it
            // would exclude the very non-responders the campaign exists to chase.
            if (series is not null)
            {
                return new Resolved
                {
                    All = targets,
                    InStatesCount = inStates.Count,
                    AlreadySent = alreadySent,
                    RespondedHere = excludedResponded,
                    OptedOut = excludedOptedOut,
                    OptedOutPeople = optedOutPeople,
                    WrongNumber = wrongNumber,
                    Series = series,
                };
            }

            // Non-responders: reached by any OTHER campaign but never submitted its form. The candidate list asks for
            // them only for the rows it shows (see GetCandidatePageAsync), not for the whole audience.
            Dictionary<string, CampaignPendingInfo> pending = loadPending
                ? await LoadPendingAsync(campaignId, null, targets.Select(c => c.ReferenceId).ToHashSet(StringComparer.OrdinalIgnoreCase), cancellationToken)
                : new Dictionary<string, CampaignPendingInfo>(StringComparer.OrdinalIgnoreCase);

            return new Resolved
            {
                All = targets,
                InStatesCount = inStates.Count,
                Pending = pending,
                AlreadySent = alreadySent,
                RespondedHere = excludedResponded,
                OptedOut = excludedOptedOut,
                OptedOutPeople = optedOutPeople,
                WrongNumber = wrongNumber,
            };
        }

        /// <summary>
        /// Candidates reached by another campaign who never submitted its form, each with the most recent such campaign.
        /// <paramref name="onlyIds"/> limits the read to those candidates (a page of the list: a few index seeks)
        /// instead of every open row of every other campaign.
        /// </summary>
        private async Task<Dictionary<string, CampaignPendingInfo>> LoadPendingAsync(
            int campaignId, List<string>? onlyIds, HashSet<string> inScope, CancellationToken cancellationToken)
        {
            IQueryable<CampaignRecipient> rows = _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.CampaignId != campaignId && !r.FormSubmitted);
            if (onlyIds is not null)
            {
                rows = rows.Where(r => onlyIds.Contains(r.ReferenceId));
            }

            // Three narrow columns, unsorted: the newest row per candidate is picked here, and each campaign's name is
            // read once instead of joined onto every row.
            var open = await rows
                .Select(r => new { r.ReferenceId, r.CampaignId, r.SentDate })
                .ToListAsync(cancellationToken);

            var newest = new Dictionary<string, (int CampaignId, DateTime? SentDate)>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in open)
            {
                if (!inScope.Contains(row.ReferenceId))
                {
                    continue;
                }

                // Newest sent first, never-sent last: the same pick as ordering by SentDate descending.
                if (!newest.TryGetValue(row.ReferenceId, out var seen)
                    || (row.SentDate is not null && (seen.SentDate is null || row.SentDate > seen.SentDate)))
                {
                    newest[row.ReferenceId] = (row.CampaignId, row.SentDate);
                }
            }

            var pending = new Dictionary<string, CampaignPendingInfo>(StringComparer.OrdinalIgnoreCase);
            if (newest.Count == 0)
            {
                return pending;
            }

            List<int> campaignIds = newest.Values.Select(v => v.CampaignId).Distinct().ToList();
            Dictionary<int, string> names = await _db.Campaigns.AsNoTracking()
                .Where(c => campaignIds.Contains(c.CampaignId))
                .ToDictionaryAsync(c => c.CampaignId, c => c.CampaignName, cancellationToken);

            foreach (var (referenceId, (id, sentDate)) in newest)
            {
                pending[referenceId] = new CampaignPendingInfo(id, names.GetValueOrDefault(id) ?? string.Empty, sentDate);
            }

            return pending;
        }

        private static HashSet<string> Clean(IEnumerable<string>? ids) =>
            (ids ?? Enumerable.Empty<string>())
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
