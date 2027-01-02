using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>How often somebody was at the club after their last visit, and for what the last time.</summary>
/// <param name="Times">On how many days: whoever dines before a concert came once.</param>
/// <param name="Last">"Carols by the fire (event), 2026-12-19".</param>
internal sealed record CameLater(int Times, string Last)
{
    /// <summary>"3 times, last: Carols by the fire (event), 2026-12-19": of the last one alone it was said that there was no other.</summary>
    public override string ToString() => Times == 1 ? $"once: {Last}" : $"{Times} times, last: {Last}";
}

/// <summary>
/// Who was at the club without a visit written down. A visit is a check-in at one of the venues and nothing else: whoever was
/// let in to an event, or came to a booking, was here as well, and would look as if nobody had seen them for months.
/// </summary>
internal static class CameToo
{
    /// <summary>The bookings somebody of the team marked as kept.</summary>
    public static readonly string[] Kept = [ReservationStatuses.CheckedIn, ReservationStatuses.Completed];

    /// <summary>The events and bookings each of them came to on a day after their last visit; whoever came to none is not in it.</summary>
    /// <param name="lastVisits">The members, and when they were last checked in; none for somebody who never was.</param>
    public static async Task<IReadOnlyDictionary<Guid, CameLater>> SinceAsync(
        AppDbContext db, Guid organizationId, IReadOnlyDictionary<Guid, DateTime?> lastVisits, TimeZoneInfo zone, CancellationToken ct)
    {
        if (lastVisits.Count == 0) return new Dictionary<Guid, CameLater>();
        var (members, now, first) = (lastVisits.Keys.ToList(), DateTime.UtcNow, lastVisits.Values.Min(v => v ?? DateTime.MinValue));
        var events = await (
            from r in db.ClubEventRegistrations.AsNoTracking()
            join e in db.ClubEvents.AsNoTracking() on r.EventId equals e.Id
            where r.OrganizationId == organizationId && r.MemberId != null && members.Contains(r.MemberId.Value) && r.Status == RegistrationStatuses.CheckedIn && e.StartAtUtc > first
            select new { Member = r.MemberId!.Value, At = e.StartAtUtc, What = e.Name + " (event)" }).ToListAsync(ct);
        var bookings = await db.ClubReservations.AsNoTracking()
            .Where(b => b.OrganizationId == organizationId && b.MemberId != null && members.Contains(b.MemberId.Value) && Kept.Contains(b.Status) && b.StartAtUtc > first && b.StartAtUtc <= now)
            .Select(b => new { Member = b.MemberId!.Value, At = b.StartAtUtc, What = b.ResourceName + " (booking)" }).ToListAsync(ct);
        return events.Concat(bookings).Select(c => (c.Member, c.At, c.What, Day: RegionalSettings.TodayIn(zone, c.At)))
            .Where(c => lastVisits[c.Member] is not DateTime visit || c.Day > RegionalSettings.TodayIn(zone, visit)).GroupBy(c => c.Member)
            .ToDictionary(c => c.Key, c => { var last = c.MaxBy(x => x.At); return new CameLater(c.Select(x => x.Day).Distinct().Count(), $"{last.What}, {last.Day:yyyy-MM-dd}"); });
    }
}
