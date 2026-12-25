using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>
/// Who was at the club without a visit written down. A visit is a check-in at one of the venues and nothing else: whoever was
/// let in to an event, or came to a booking, was here as well, and would look as if nobody had seen them for months.
/// </summary>
internal static class CameToo
{
    /// <summary>The bookings somebody of the team marked as kept.</summary>
    public static readonly string[] Kept = [ReservationStatuses.CheckedIn, ReservationStatuses.Completed];

    /// <summary>
    /// The last event or booking each of them came to on a day after their last visit: "event: Carols by the fire, 2026-12-19".
    /// </summary>
    /// <param name="lastVisits">The members, and when they were last checked in; none for somebody who never was.</param>
    public static async Task<IReadOnlyDictionary<Guid, string>> SinceAsync(
        AppDbContext db, Guid organizationId, IReadOnlyDictionary<Guid, DateTime?> lastVisits, TimeZoneInfo zone, CancellationToken ct)
    {
        if (lastVisits.Count == 0) return new Dictionary<Guid, string>();
        var (members, now, first) = (lastVisits.Keys.ToList(), DateTime.UtcNow, lastVisits.Values.Min(v => v ?? DateTime.MinValue));
        var events = await (
            from r in db.ClubEventRegistrations.AsNoTracking()
            join e in db.ClubEvents.AsNoTracking() on r.EventId equals e.Id
            where r.OrganizationId == organizationId && r.MemberId != null && members.Contains(r.MemberId.Value) && r.Status == RegistrationStatuses.CheckedIn && e.StartAtUtc > first
            select new { Member = r.MemberId!.Value, At = e.StartAtUtc, What = "event: " + e.Name }).ToListAsync(ct);
        var bookings = await db.ClubReservations.AsNoTracking()
            .Where(b => b.OrganizationId == organizationId && b.MemberId != null && members.Contains(b.MemberId.Value) && Kept.Contains(b.Status) && b.StartAtUtc > first && b.StartAtUtc <= now)
            .Select(b => new { Member = b.MemberId!.Value, At = b.StartAtUtc, What = "booking: " + b.ResourceName }).ToListAsync(ct);
        return events.Concat(bookings).GroupBy(c => c.Member).Select(c => c.MaxBy(x => x.At)!)
            .Where(c => lastVisits[c.Member] is not DateTime visit || RegionalSettings.TodayIn(zone, c.At) > RegionalSettings.TodayIn(zone, visit))
            .ToDictionary(c => c.Member, c => $"{c.What}, {LookText.Day(c.At, zone)}");
    }
}
