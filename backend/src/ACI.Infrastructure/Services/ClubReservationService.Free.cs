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
        var holding = (await Holding(organizationId, fromUtc, toUtc)
                .OrderBy(r => r.StartAtUtc).ThenBy(r => r.CreatedAtUtc)
                .ToListAsync(ct))
            .ToLookup(r => r.ResourceId);
        return resources.Select(resource => Free(resource, holding[resource.Id].ToList(), fromUtc, toUtc, party, minutes, zone)).ToList();
    }

    private static ResourceFreeTimes Free(ClubResource resource, List<ClubReservation> holding, DateTime from, DateTime to, int party, int minutes, TimeZoneInfo zone)
    {
        // Even with nothing booked: closed, or too small for them.
        var never = resource.Active ? Clash(resource, [], from, party, zone) : DomainErrors.Reservation.ResourceInactive;
        if (never != null) return new ResourceFreeTimes(ToDto(resource), [], never.Description);

        // What is there changes only where a booking begins or ends, so the rule is asked once
        // for each piece between two such moments, and neighbours it lets through are one time.
        var edges = holding.SelectMany(r => new[] { r.StartAtUtc, r.EndAtUtc }).Where(at => at > from && at < to)
            .Append(from).Append(to).Distinct().Order().ToList();
        var free = new List<FreeTime>();
        foreach (var (start, end) in edges.Zip(edges.Skip(1)))
        {
            if (Clash(resource, holding.Where(r => r.StartAtUtc < end && r.EndAtUtc > start).ToList(), start, party, zone) != null) continue;
            if (free.Count > 0 && free[^1].ToUtc == start) free[^1] = free[^1] with { ToUtc = end };
            else free.Add(new FreeTime(start, end));
        }
        free.RemoveAll(f => f.ToUtc - f.FromUtc < TimeSpan.FromMinutes(minutes));
        return new ResourceFreeTimes(ToDto(resource), free, free.Count > 0 ? null : Clash(resource, holding, from, party, zone)?.Description);
    }
}
