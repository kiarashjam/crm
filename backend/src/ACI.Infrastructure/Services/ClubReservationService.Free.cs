using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services;

/// <summary>When the club's resources are free, worked out by the rule that a booking is checked against.</summary>
public sealed partial class ClubReservationService
{
    public async Task<IReadOnlyList<ResourceFreeTimes>> FreeAsync(Guid? organizationId, DateTime fromUtc, DateTime toUtc, int party, int minutes, CancellationToken ct = default)
    {
        var zone = await ZoneAsync(organizationId, ct);
        var resources = await _db.ClubResources.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId)
            .OrderBy(r => r.SortOrder).ThenBy(r => r.Name)
            .ToListAsync(ct);
        // One that ends just as the time begins, or begins as it ends, is in nobody's way and still says who is there before or after.
        var near = (await Holding(organizationId, fromUtc.AddTicks(-1), toUtc.AddTicks(1))
                .OrderBy(r => r.StartAtUtc).ThenBy(r => r.CreatedAtUtc)
                .ToListAsync(ct))
            .ToLookup(r => r.ResourceId);
        return resources.Select(resource => Free(resource, near[resource.Id].ToList(), fromUtc, toUtc, party, minutes, zone)).ToList();
    }

    private static ResourceFreeTimes Free(ClubResource resource, List<ClubReservation> near, DateTime from, DateTime to, int party, int minutes, TimeZoneInfo zone)
    {
        // Even with nothing booked: closed, or too small for them.
        var never = resource.Active ? Clash(resource, [], from, party, zone) : DomainErrors.Reservation.ResourceInactive;
        if (never != null) return new ResourceFreeTimes(ToDto(resource), [], never.Description);

        // What is there changes only where a booking begins or ends, so the rule is asked once
        // for each piece between two such moments, and neighbours it lets through are one time.
        var holding = near.Where(r => r.StartAtUtc < to && r.EndAtUtc > from).ToList();
        var edges = holding.SelectMany(r => new[] { r.StartAtUtc, r.EndAtUtc }).Where(at => at > from && at < to)
            .Append(from).Append(to).Distinct().Order().ToList();
        var free = new List<FreeTime>();
        foreach (var (start, end) in edges.Zip(edges.Skip(1)))
        {
            var there = holding.Where(r => r.StartAtUtc < end && r.EndAtUtc > start).ToList();
            if (Clash(resource, there, start, party, zone) != null) continue;
            var people = there.Sum(r => r.PartySize);
            if (free.Count > 0 && free[^1].ToUtc == start) free[^1] = free[^1] with { ToUtc = end, MostThere = Math.Max(free[^1].MostThere, people) };
            else free.Add(new FreeTime(start, end, people, [], []));
        }
        free.RemoveAll(f => f.ToUtc - f.FromUtc < TimeSpan.FromMinutes(minutes));

        bool Taken(DateTime at) => Clash(resource, near.Where(r => r.StartAtUtc <= at && r.EndAtUtc > at).ToList(), at, party, zone) != null;
        IReadOnlyList<SpaceHeld> Held(Func<ClubReservation, bool> which) => near.Where(which).Select(r => new SpaceHeld(r.MemberName, r.PartySize, r.StartAtUtc, r.EndAtUtc, r.Status)).ToList();
        return new ResourceFreeTimes(ToDto(resource), free.Select(f => f with
        {
            Before = Taken(f.FromUtc.AddTicks(-1)) ? Held(r => r.EndAtUtc == f.FromUtc) : [],
            After = Taken(f.ToUtc) ? Held(r => r.StartAtUtc == f.ToUtc) : [],
        }).ToList(), free.Count > 0 ? null : Clash(resource, holding, from, party, zone)?.Description);
    }
}
