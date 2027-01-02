using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Services.Retention;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>
/// What somebody at the front desk has to know of a member with only the name to go by: when they were last here,
/// what they come for next, and whether the membership is about to end. Of the one who fits best also where the phone
/// number stands, because that is asked next and is never given here.
/// </summary>
internal static class MemberGlance
{
    private const int MostNext = 2;

    /// <summary>"last here 2026-12-12, next: Dining room 2026-12-30 19:00 and New Year's Eve dinner 2026-12-31 19:00, renews: 2026-12-29, in 4 days".</summary>
    public static async Task<IReadOnlyDictionary<Guid, string?>> OfAsync(AppDbContext db, Guid organizationId, IReadOnlyList<Guid> members, TimeZoneInfo zone, CancellationToken ct)
    {
        if (members.Count == 0) return new Dictionary<Guid, string?>();
        var now = DateTime.UtcNow;
        var theirs = db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId && members.Contains(m.Id));
        var known = await theirs.Select(m => new
        {
            m.Id, m.Status, m.RenewsAtUtc, Phone = m.Phone != null && m.Phone != "", Email = m.Email != null && m.Email != "",
            LastVisit = db.ClubVisits.Where(v => v.OrganizationId == organizationId && v.MemberId == m.Id).Max(v => (DateTime?)v.VisitedAtUtc),
        }).ToListAsync(ct);
        var renewing = (await theirs.NotMarkedNotRenewing(db).Select(m => m.Id).ToListAsync(ct)).ToHashSet();
        var came = await CameToo.SinceAsync(db, organizationId, known.ToDictionary(m => m.Id, m => m.LastVisit), zone, ct);
        var bookings = await db.ClubReservations.AsNoTracking()
            .Where(b => b.OrganizationId == organizationId && b.MemberId != null && members.Contains(b.MemberId.Value) && b.EndAtUtc >= now && ReservationStatuses.Holding.Contains(b.Status))
            .Select(b => new { Member = b.MemberId!.Value, What = b.ResourceName, At = b.StartAtUtc, b.Status }).ToListAsync(ct);
        var events = await (
            from r in db.ClubEventRegistrations.AsNoTracking()
            join e in db.ClubEvents.AsNoTracking() on r.EventId equals e.Id
            where r.OrganizationId == organizationId && r.MemberId != null && members.Contains(r.MemberId.Value) && e.EndAtUtc >= now && e.Status != ClubEventStatuses.Cancelled
                && (r.Status == RegistrationStatuses.Reserved || r.Status == RegistrationStatuses.CheckedIn || r.Status == RegistrationStatuses.Waitlisted)
            select new { Member = r.MemberId!.Value, What = e.Name, At = e.StartAtUtc, r.Status }).ToListAsync(ct);
        var next = bookings.Concat(events).ToLookup(n => n.Member);
        return known.ToDictionary(m => m.Id, m =>
        {
            var soon = m.Status is "Active" or "Paused" && LookText.DaysSince(m.RenewsAtUtc, zone) is >= -RenewalMarks.SoonDays and <= 0;
            var coming = next[m.Id].OrderBy(n => n.At).ThenBy(n => n.What).ToList();
            return LookText.Join(", ",
                came.TryGetValue(m.Id, out var later) ? $"last here for {later.Last}" : m.LastVisit is DateTime visit ? $"last here {LookText.Day(visit, zone)}" : "never checked in",
                coming.Count == 0 ? null : "next: " + string.Join(" and ", coming.Take(MostNext).Select(n => $"{n.What} {LookText.Day(n.At, zone)} {LookText.Time(n.At, zone)}{Mark(n.Status)}")) + (coming.Count > MostNext ? $" and {coming.Count - MostNext} more" : ""),
                soon ? $"renews: {RenewalMarks.Renews(m.RenewsAtUtc, renewing.Contains(m.Id), zone)}" : null,
                m.Id == members[0] ? Reach(m.Phone, m.Email) : null);
        });
    }

    private static string Reach(bool phone, bool email) => (phone, email) switch
    {
        (true, true) => "phone and e-mail stand on their page",
        (true, false) => "the phone number stands on their page, no e-mail is entered",
        (false, true) => "the e-mail stands on their page, no phone number is entered",
        _ => "neither a phone number nor an e-mail is entered",
    };

    private static string Mark(string status) => status switch
    {
        ReservationStatuses.Pending => " (not confirmed)",
        RegistrationStatuses.Waitlisted => " (on the waiting list)",
        _ => "",
    };
}
