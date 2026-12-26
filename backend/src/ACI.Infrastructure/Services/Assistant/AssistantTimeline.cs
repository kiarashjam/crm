using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>What the team logged, as Claude is given it: the same entries, in the same words, on a record and in a list.</summary>
internal static class AssistantTimeline
{
    /// <summary>
    /// The entries this person may see. One on no record at all is what a deleted record left
    /// behind, perhaps a private deal: it stays with whoever wrote it and who may see every deal.
    /// </summary>
    public static IQueryable<Activity> TimelineOf(this AppDbContext db, Guid userId, Guid organizationId) =>
        db.Activities.AsNoTracking().VisibleTo(db, userId, organizationId)
            .Where(a => a.LeadId != null || a.ContactId != null || a.DealId != null || a.UserId == userId
                || db.OrganizationMembers.Where(m => m.OrganizationId == organizationId && m.UserId == userId).Any(DealVisibility.SeesAllDeals));

    /// <summary>
    /// The entries that belong to a record. A lead and the contact it became are one person, and a
    /// company has those of its people and deals.
    /// </summary>
    public static async Task<Expression<Func<Activity, bool>>> EntriesOnAsync(this AppDbContext db, string kind, Guid id, Guid organizationId, CancellationToken ct)
    {
        switch (kind)
        {
            case LookKinds.Lead:
                var contact = await db.Leads.Where(l => l.Id == id && l.OrganizationId == organizationId).Select(l => l.ConvertedToContactId).FirstOrDefaultAsync(ct);
                return a => a.LeadId == id || (contact != null && a.ContactId == contact);
            case LookKinds.Contact:
                var leads = await db.Leads.Where(l => l.ConvertedToContactId == id && l.OrganizationId == organizationId).Select(l => l.Id).ToListAsync(ct);
                return a => a.ContactId == id || (a.LeadId != null && leads.Contains(a.LeadId.Value));
            case LookKinds.Deal:
                return a => a.DealId == id;
            case LookKinds.Company:
                return a => a.Contact!.CompanyId == id || a.Deal!.CompanyId == id || a.Lead!.CompanyId == id;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind), kind, "This kind has no timeline.");
        }
    }

    /// <summary>One page of entries, newest first, each with what it is on: first the record it was put on.</summary>
    /// <param name="sales">Whether that may be a lead or a deal (the Sales module).</param>
    /// <param name="page">The record whose page this is, which goes without saying.</param>
    public static async Task<List<LookHistoryDto>> ReadAsync(
        this IQueryable<Activity> entries, AppDbContext db, Guid organizationId, int skip, int take, bool sales, Guid? page, CancellationToken ct)
    {
        var rows = await entries.OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.CreatedAtUtc).ThenBy(a => a.Id).Skip(skip).Take(take)
            .Select(a => new
            {
                a.Id, a.Type, a.Subject, a.Body, a.Outcome, a.DurationMinutes, a.Direction, a.OccurredAtUtc, Who = a.User.Name,
                a.LeadId, Lead = a.Lead!.Name, a.ContactId, Contact = a.Contact!.Name, a.DealId, Deal = a.Deal!.Name,
                DealWithId = a.Deal!.ContactId, DealWith = a.Deal!.Contact!.Name,
            }).ToListAsync(ct);
        // A meeting booked on the website is on the timeline under its own id, with the words typed there.
        var ids = rows.Select(a => a.Id).ToList();
        var booked = await db.MeetingBookings.AsNoTracking().Where(m => m.OrganizationId == organizationId && ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Status, ct);
        return rows.Select(a =>
        {
            var status = booked.GetValueOrDefault(a.Id);
            var fromOutside = IsReply(a.Type, a.Direction) || status != null;
            var kind = LookKinds.OfActivity(a.Type);
            // The app ends its own updates with a line of codes for itself (LeadStatusDerivation).
            var body = kind == null ? a.Body?.Split("\n[auto-status ")[0] : a.Body;
            // A request answered before its text was put right still says that it waits.
            if (status is not (null or MeetingBookingStatuses.Requested)) body = MeetingBookingService.Answered(body);
            var on = new List<LookNameDto>();
            if (sales && a.LeadId is Guid lead && lead != page) on.Add(new(LookKinds.Lead, lead, a.Lead));
            if (a.ContactId is Guid contact && contact != page) on.Add(new(LookKinds.Contact, contact, a.Contact));
            if (sales && a.DealId is Guid deal && deal != page) on.Add(new(LookKinds.Deal, deal, a.Deal));
            // A deal's name does not always say whom it is with.
            if (a.DealId != null && a.DealId != page && a.ContactId == null && a.DealWithId is Guid with && with != page) on.Add(new(LookKinds.Contact, with, a.DealWith));
            return new LookHistoryDto(
                LookText.Utc(a.OccurredAtUtc), kind == null ? "update" : LookText.Words(a.Type)!.ToLowerInvariant(), fromOutside ? null : a.Who,
                LookText.Clip(LookText.Join(". ", a.Subject, LookText.Join(", ", LookText.Words(a.Outcome), a.DurationMinutes is int minutes ? $"{minutes} minutes" : null), body)),
                fromOutside, kind, kind == null ? null : a.Id, on.Count == 0 ? null : on, ActivityFacts.HasDirection(a.Type) ? a.Direction ?? LookHistoryDto.NotKnown : null);
        }).ToList();
    }

    /// <summary>A customer's answer by e-mail. It is kept under the name of the colleague they answered.</summary>
    public static bool IsReply(string type, string? direction) => type == "email" && direction == ActivityFacts.Inbound;
}
