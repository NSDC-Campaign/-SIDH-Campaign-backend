using Microsoft.EntityFrameworkCore;
using SIDH_Api.DTOs;
using SIDH_Api.DTOs.ContactHistory;
using SIDH_Api.Entities;
using SIDH_Api.Helpers;
using SIDH_Api.Interfaces;
using static SIDH_Api.Helpers.ContactHistoryRules;

namespace SIDH_Api.Services
{
    public class ContactHistoryService : IContactHistoryService
    {
        public const int MaxTimeline = 200;

        private readonly SidhContext _db;

        public ContactHistoryService(SidhContext db)
        {
            _db = db;
        }

        public async Task<ServiceResult<ContactHistoryResponse>> GetAsync(string referenceId, CancellationToken cancellationToken = default)
        {
            string reference = (referenceId ?? string.Empty).Trim();
            if (reference.Length == 0 || reference.Length > 100)
            {
                return ServiceResult<ContactHistoryResponse>.Fail("A reference ID is required.");
            }

            // Only what is needed to count: the campaign, a date and a status. No tokens, message ids, error text or links.
            var sms = await _db.Smslogs.AsNoTracking().Where(l => l.ReferenceId == reference)
                .Select(l => new { l.CampaignId, Date = l.SentDate ?? l.DeliveredDate, Status = l.DeliveryStatus })
                .ToListAsync(cancellationToken);
            var whatsApp = await _db.WhatsAppLogs.AsNoTracking().Where(l => l.ReferenceId == reference)
                .Select(l => new { l.CampaignId, Date = l.SentDate ?? l.DeliveredDate ?? l.ReadDate, Status = l.DeliveryStatus })
                .ToListAsync(cancellationToken);
            var voice = await _db.Ivrslogs.AsNoTracking().Where(l => l.ReferenceId == reference)
                .Select(l => new { l.CampaignId, Date = l.StartedOn ?? l.EndedOn, Status = l.CallStatus })
                .ToListAsync(cancellationToken);

            // Agents' calls from the dialer are voice contact too (kept in their own log, apart from automated IVRS calls).
            voice.AddRange(await _db.DialerCalls.AsNoTracking().Where(l => l.ReferenceId == reference)
                .Select(l => new { l.CampaignId, Date = l.StartedOn ?? l.EndedOn ?? (DateTime?)l.CreatedDate, Status = l.CallStatus })
                .ToListAsync(cancellationToken));

            var events = new List<Event>();
            events.AddRange(sms.Where(l => IsAttempt(l.Date, l.Status)).Select(l => new Event(Sms, l.CampaignId, l.Date, l.Status)));
            events.AddRange(whatsApp.Where(l => IsAttempt(l.Date, l.Status)).Select(l => new Event(WhatsApp, l.CampaignId, l.Date, l.Status)));
            events.AddRange(voice.Where(l => IsAttempt(l.Date, l.Status)).Select(l => new Event(Voice, l.CampaignId, l.Date, l.Status)));

            var recipients = await _db.CampaignRecipients.AsNoTracking().Where(r => r.ReferenceId == reference)
                .Select(r => new { r.CampaignId, r.SentDate, r.FormSubmitted })
                .ToListAsync(cancellationToken);

            List<int> campaignIds = events.Select(e => e.CampaignId).Concat(recipients.Select(r => r.CampaignId)).Distinct().ToList();
            Dictionary<int, (string Name, string Channel)> campaigns = (await _db.Campaigns.AsNoTracking()
                    .Where(c => campaignIds.Contains(c.CampaignId))
                    .Select(c => new { c.CampaignId, c.CampaignName, c.Channel })
                    .ToListAsync(cancellationToken))
                .ToDictionary(c => c.CampaignId, c => (c.CampaignName, c.Channel));

            IReadOnlyList<ChannelSummary> summary = Summarise(events);
            var dated = events.Where(e => e.Date is not null).Select(e => e.Date!.Value).ToList();

            var response = new ContactHistoryResponse
            {
                ReferenceId = reference,
                TotalAttempts = events.Count,
                ChannelsUsed = summary.Count(s => s.Attempts > 0),
                Campaigns = campaignIds.Count,
                FirstContact = dated.Count > 0 ? dated.Min() : null,
                LastContact = dated.Count > 0 ? dated.Max() : null,
                Channels = summary.Select(s => new ChannelCount
                {
                    Channel = s.Channel,
                    Attempts = s.Attempts,
                    Reached = s.Reached,
                    Failed = s.Failed,
                    Other = s.Other,
                    FirstContact = s.First,
                    LastContact = s.Last,
                }).ToList(),
            };

            foreach (int id in campaignIds)
            {
                List<Event> own = events.Where(e => e.CampaignId == id).ToList();
                var recipient = recipients.Where(r => r.CampaignId == id).OrderByDescending(r => r.SentDate).FirstOrDefault();
                var ownDates = own.Where(e => e.Date is not null).Select(e => e.Date!.Value).ToList();

                response.ByCampaign.Add(new CampaignContact
                {
                    CampaignId = id,
                    CampaignName = campaigns.TryGetValue(id, out var c) ? c.Name : $"(campaign {id} no longer exists)",
                    CampaignChannel = campaigns.TryGetValue(id, out var c2) ? c2.Channel : string.Empty,
                    Sms = own.Count(e => e.Channel == Sms),
                    WhatsApp = own.Count(e => e.Channel == WhatsApp),
                    Voice = own.Count(e => e.Channel == Voice),
                    Included = recipient is not null,
                    FormLinkSentDate = recipient?.SentDate,
                    FormSubmitted = recipients.Any(r => r.CampaignId == id && r.FormSubmitted),
                    LastContact = ownDates.Count > 0 ? ownDates.Max() : recipient?.SentDate,
                });
            }

            response.ByCampaign = response.ByCampaign
                .OrderByDescending(c => c.LastContact ?? DateTime.MinValue)
                .ThenByDescending(c => c.CampaignId)
                .ToList();

            List<Event> ordered = events
                .OrderByDescending(e => e.Date ?? DateTime.MinValue)
                .ToList();
            response.TimelineTruncated = ordered.Count > MaxTimeline;
            response.Timeline = ordered.Take(MaxTimeline).Select(e => new ContactEvent
            {
                Date = e.Date,
                Channel = e.Channel,
                CampaignId = e.CampaignId,
                CampaignName = campaigns.TryGetValue(e.CampaignId, out var c) ? c.Name : $"(campaign {e.CampaignId} no longer exists)",
                Status = e.Status,
                Outcome = Outcome(e.Channel, e.Status),
            }).ToList();

            response.OptOuts = await _db.ContactSuppressions.AsNoTracking()
                .Where(s => s.ReferenceId == reference && s.RemovedDate == null)
                .OrderBy(s => s.SuppressionId)
                .Select(s => new ActiveOptOut { Channel = s.Channel, Reason = s.Reason, CreatedDate = s.CreatedDate })
                .ToListAsync(cancellationToken);

            response.NumberFlags = await _db.NumberFlags.AsNoTracking()
                .Where(f => f.ReferenceId == reference && f.ClearedDate == null)
                .OrderBy(f => f.NumberFlagId)
                .Select(f => new ActiveNumberFlag { Channel = f.Channel, Reason = f.Reason, FlaggedDate = f.FlaggedDate })
                .ToListAsync(cancellationToken);

            return ServiceResult<ContactHistoryResponse>.Ok(response);
        }
    }
}
