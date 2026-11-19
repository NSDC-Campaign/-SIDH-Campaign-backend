using Microsoft.EntityFrameworkCore;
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
        private readonly ILogger<CampaignAudienceService> _logger;

        public CampaignAudienceService(
            SidhContext db,
            ISidhCandidateService sidh,
            IStateService states,
            ISuppressionService suppressions,
            INumberFlagService flags,
            ILogger<CampaignAudienceService> logger)
        {
            _db = db;
            _sidh = sidh;
            _states = states;
            _suppressions = suppressions;
            _flags = flags;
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
            int excludedPending = 0;
            int excludedAlreadySent = 0;
            int excludedWrongNumber = 0;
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
                        excludedWrongNumber++;
                    }

                    continue;
                }

                if (resolved.AlreadySent.ContainsKey(candidate.ReferenceId)
                    && !resendOptedIn.Contains(candidate.ReferenceId))
                {
                    excludedAlreadySent++;
                    continue;
                }

                if (resolved.Pending.ContainsKey(candidate.ReferenceId) && !optedIn.Contains(candidate.ReferenceId))
                {
                    excludedPending++;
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
                ExcludedPending = excludedPending,
                ExcludedAlreadySent = excludedAlreadySent,
                ExcludedWrongNumber = excludedWrongNumber,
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

            try
            {
                int count = await _sidh.CountAsync(stateIds, cancellationToken);
                return ServiceResult<CampaignCandidateCount>.Ok(new CampaignCandidateCount { CampaignId = campaignId, StateIds = stateIds, InStates = count });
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

            Resolved resolved;
            try
            {
                resolved = await ResolveCoreAsync(campaign, null, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while listing candidates of campaign {CampaignId}.", campaignId);
                return ServiceResult<CampaignCandidatePage>.Fail("Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            // Search by reference ID or name, within the campaign's audience only.
            string term = (search ?? string.Empty).Trim();
            IEnumerable<SidhCandidate> matching = term.Length == 0
                ? resolved.All
                : resolved.All.Where(c => c.ReferenceId.Contains(term, StringComparison.OrdinalIgnoreCase)
                                          || (c.FullName?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false));
            List<SidhCandidate> found = matching.ToList();

            var result = new CampaignCandidatePage
            {
                Total = found.Count,
                AudienceTotal = resolved.All.Count,
                Page = page,
                PageSize = pageSize,
                Items = found
                    .Skip((page - 1) * pageSize)
                    .Take(pageSize)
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
                            : resolved.Pending.ContainsKey(c.ReferenceId) ? "Pending"
                            : "Included",
                    })
                    .ToList(),
            };

            return ServiceResult<CampaignCandidatePage>.Ok(result);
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
            catch (Exception ex)
            {
                _logger.LogError(ex, "SIDH candidate fetch failed while previewing the audience of campaign {CampaignId}.", campaignId);
                return ServiceResult<CampaignPushPreview>.Fail(
                    "Could not reach SIDH to resolve candidates.", StatusCodes.Status502BadGateway);
            }

            var preview = new CampaignPushPreview
            {
                CampaignId = campaignId,
                OzonetelCampaignName = campaign.OzonetelCampaignName,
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
            Campaign campaign, List<string>? referenceIds, CancellationToken cancellationToken)
        {
            int campaignId = campaign.CampaignId;

            // Matching is id-based: the campaign's target StateIds against the
            // candidate's state name resolved to its id at this boundary — SIDH only
            // reports names, but the id is the unique key everywhere in this app.
            HashSet<int> targetStateIds = (await _db.CampaignStates.AsNoTracking()
                    .Where(cs => cs.CampaignId == campaignId)
                    .Select(cs => cs.StateId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            IReadOnlyDictionary<string, int> stateIdByName = await _states.GetStateIdMapAsync(cancellationToken);

            // Only the campaign's own states are read from SIDH (its state filter), unless the campaign follows up an
            // earlier one: that counts who is no longer in SIDH at all, which needs everyone. With the whole list already
            // held (the background refresh), the states are picked from it with no request at all.
            bool needsEveryone = targetStateIds.Count == 0
                || Helpers.CampaignAudience.IsSeriesFilter(campaign.AudienceMode ?? Helpers.CampaignAudience.All);
            IReadOnlyList<SidhCandidate> allCandidates = needsEveryone
                ? await _sidh.GetCandidatesAsync(cancellationToken)
                : await _sidh.GetCandidatesInStatesAsync(targetStateIds, cancellationToken);

            // Prefer the id SIDH now reports directly; fall back to resolving the
            // state name for older payloads without one.
            List<SidhCandidate> inStates = allCandidates
                .Where(c => targetStateIds.Count == 0
                            || (c.StateId is int direct && targetStateIds.Contains(direct))
                            || (c.StateId is null
                                && c.State is not null
                                && stateIdByName.TryGetValue(c.State.Trim(), out int sid)
                                && targetStateIds.Contains(sid)))
                .ToList();

            IEnumerable<SidhCandidate> query = inStates;

            // --- What THIS campaign has already done. The recipient row is written
            // before anything leaves, so row-existence alone means "a link was
            // minted", not "the candidate was reached" — SentDate is what marks a
            // successful hand-over (an accepted Ozonetel batch, an accepted WhatsApp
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
                query = query.Where(c => picked.Contains(c.ReferenceId));
            }

            // The whole audience: no cap here. Each send caps what it contacts in one go (a dialer push sends at most
            // a chunk per call, WhatsApp its own limit), and the preview caps the names it returns.
            List<SidhCandidate> targets = query.ToList();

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
                    WrongNumber = wrongNumber,
                    Series = series,
                };
            }

            // Non-responders: reached by any OTHER campaign but never submitted its
            // form. Ordered newest-first so the most recent campaign is reported.
            var inScope = targets.Select(c => c.ReferenceId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var pendingRows = await _db.CampaignRecipients.AsNoTracking()
                .Where(r => r.CampaignId != campaignId && !r.FormSubmitted)
                .OrderByDescending(r => r.SentDate)
                .Select(r => new
                {
                    r.ReferenceId,
                    r.CampaignId,
                    CampaignName = r.Campaign.CampaignName,
                    r.SentDate,
                })
                .ToListAsync(cancellationToken);

            var pending = new Dictionary<string, CampaignPendingInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in pendingRows)
            {
                if (!inScope.Contains(row.ReferenceId) || pending.ContainsKey(row.ReferenceId))
                {
                    continue;
                }

                pending[row.ReferenceId] = new CampaignPendingInfo(row.CampaignId, row.CampaignName, row.SentDate);
            }

            return new Resolved
            {
                All = targets,
                InStatesCount = inStates.Count,
                Pending = pending,
                AlreadySent = alreadySent,
                RespondedHere = excludedResponded,
                OptedOut = excludedOptedOut,
                WrongNumber = wrongNumber,
            };
        }

        private static HashSet<string> Clean(IEnumerable<string>? ids) =>
            (ids ?? Enumerable.Empty<string>())
                .Where(r => !string.IsNullOrWhiteSpace(r))
                .Select(r => r.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }
}
