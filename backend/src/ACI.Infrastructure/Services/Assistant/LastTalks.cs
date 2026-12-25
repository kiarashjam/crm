using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>
/// When the team and somebody last spoke or wrote to each other, as far as it was put down: whether a person was contacted
/// is told by this, and not by a status. A note about them is no talk with them, and neither is a meeting that is still to
/// come or that was only asked for on the website.
/// </summary>
/// <remarks>
/// A lead, the contact it became and their deal are one person to the team, so a call on the one is not missing on the
/// other. An entry on somebody else's private deal is left out.
/// </remarks>
internal static class LastTalks
{
    private static readonly string[] Types = ["call", "meeting", "email", "video", "demo"];

    /// <summary>With each of these leads, the team's own answers, and with the contact it became. One without any is left out, here and below.</summary>
    public static async Task<IReadOnlyDictionary<Guid, DateTime>> OfLeadsAsync(AppDbContext db, IReadOnlyCollection<Guid> leads, Guid userId, Guid organizationId, CancellationToken ct)
    {
        if (leads.Count == 0) return new Dictionary<Guid, DateTime>();
        var them = await db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && leads.Contains(l.Id)).Select(l => new { l.Id, l.LastContactedAt, l.ConvertedToContactId }).ToDictionaryAsync(l => l.Id, ct);
        var contacts = await OfContactsAsync(db, them.Values.Select(l => l.ConvertedToContactId).OfType<Guid>().Distinct().ToList(), userId, organizationId, ct);
        return Latest(them.Keys, id => [them[id].LastContactedAt, them[id].ConvertedToContactId is Guid became && contacts.TryGetValue(became, out var at) ? at : null]);
    }

    /// <summary>With each of these contacts, before they were one as well.</summary>
    public static async Task<IReadOnlyDictionary<Guid, DateTime>> OfContactsAsync(AppDbContext db, IReadOnlyCollection<Guid> contacts, Guid userId, Guid organizationId, CancellationToken ct)
    {
        if (contacts.Count == 0) return new Dictionary<Guid, DateTime>();
        var leads = await db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && l.ConvertedToContactId != null && contacts.Contains(l.ConvertedToContactId.Value))
            .Select(l => new { l.Id, Contact = l.ConvertedToContactId!.Value, l.LastContactedAt }).ToListAsync(ct);
        var on = await OnAsync(db, [.. contacts, .. leads.Select(l => l.Id)], userId, organizationId, ct);
        return Latest(contacts, id => [on.GetValueOrDefault(id), .. leads.Where(l => l.Contact == id).SelectMany(l => new[] { l.LastContactedAt, on.GetValueOrDefault(l.Id) })]);
    }

    /// <summary>On each of these deals, with its contact, or with the lead it came from.</summary>
    public static async Task<IReadOnlyDictionary<Guid, DateTime>> OfDealsAsync(AppDbContext db, IReadOnlyCollection<Guid> deals, Guid userId, Guid organizationId, CancellationToken ct)
    {
        if (deals.Count == 0) return new Dictionary<Guid, DateTime>();
        var with = await db.Deals.AsNoTracking().Where(d => deals.Contains(d.Id) && d.ContactId != null).ToDictionaryAsync(d => d.Id, d => d.ContactId!.Value, ct);
        var leads = await db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && l.ConvertedToDealId != null && deals.Contains(l.ConvertedToDealId.Value))
            .Select(l => new { l.Id, Deal = l.ConvertedToDealId!.Value, l.LastContactedAt }).ToListAsync(ct);
        var contacts = await OfContactsAsync(db, with.Values.Distinct().ToList(), userId, organizationId, ct);
        var on = await OnAsync(db, [.. deals, .. leads.Select(l => l.Id)], userId, organizationId, ct);
        return Latest(deals, id =>
        [
            on.GetValueOrDefault(id), with.TryGetValue(id, out var contact) && contacts.TryGetValue(contact, out var at) ? at : null,
            .. leads.Where(l => l.Deal == id).SelectMany(l => new[] { l.LastContactedAt, on.GetValueOrDefault(l.Id) }),
        ]);
    }

    /// <summary>With anybody of a company, or on a deal with it.</summary>
    public static async Task<DateTime?> OfCompanyAsync(AppDbContext db, Guid company, Guid userId, Guid organizationId, CancellationToken ct)
    {
        return new[]
        {
            await TalksIn(db, userId, organizationId).Where(await db.EntriesOnAsync(LookKinds.Company, company, organizationId, ct)).MaxAsync(a => (DateTime?)a.OccurredAtUtc, ct),
            await db.Leads.Where(l => l.OrganizationId == organizationId && l.CompanyId == company).MaxAsync(l => l.LastContactedAt, ct),
        }.Max();
    }

    /// <summary>What the team put down of what was: an entry in the calendar for next week is nothing yet, and neither is a meeting nobody confirmed.</summary>
    public static IQueryable<Activity> WrittenDown(AppDbContext db, Guid userId, Guid organizationId)
    {
        var now = DateTime.UtcNow;
        return db.TimelineOf(userId, organizationId).Where(a => a.OccurredAtUtc <= now && !db.MeetingBookings.Any(m => m.Id == a.Id && m.Status != MeetingBookingStatuses.Booked));
    }

    private static IQueryable<Activity> TalksIn(AppDbContext db, Guid userId, Guid organizationId) => WrittenDown(db, userId, organizationId).Where(a => Types.Contains(a.Type));

    /// <summary>The last talk that stands on each of these records itself, whatever kind it is.</summary>
    private static async Task<IReadOnlyDictionary<Guid, DateTime?>> OnAsync(AppDbContext db, IReadOnlyCollection<Guid> records, Guid userId, Guid organizationId, CancellationToken ct)
    {
        var talks = await TalksIn(db, userId, organizationId)
            .Where(a => (a.LeadId != null && records.Contains(a.LeadId.Value)) || (a.ContactId != null && records.Contains(a.ContactId.Value)) || (a.DealId != null && records.Contains(a.DealId.Value)))
            .GroupBy(a => new { a.LeadId, a.ContactId, a.DealId }).Select(g => new { g.Key.LeadId, g.Key.ContactId, g.Key.DealId, At = g.Max(a => a.OccurredAtUtc) }).ToListAsync(ct);
        return talks.SelectMany(t => new[] { t.LeadId, t.ContactId, t.DealId }.OfType<Guid>().Select(id => (Id: id, t.At))).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => (DateTime?)g.Max(t => t.At));
    }

    private static IReadOnlyDictionary<Guid, DateTime> Latest(IEnumerable<Guid> records, Func<Guid, IEnumerable<DateTime?>> talks) =>
        records.Distinct().Select(id => (Id: id, At: talks(id).Max())).Where(r => r.At != null).ToDictionary(r => r.Id, r => r.At!.Value);
}
