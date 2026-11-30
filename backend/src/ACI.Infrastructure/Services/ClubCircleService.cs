using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services;

/// <summary>
/// The club's circles of members who share an interest (see <see cref="IClubCircles"/>), read
/// from the member field's options and values, visits, door check-ins and invitation rounds.
/// </summary>
/// <remarks>
/// <para>
/// Current members are those the Members list counts as active: status Active and not erased.
/// A member is <b>new</b> to a circle when the row for its option was written in the last
/// <see cref="NewDays"/> days (a multiselect keeps the row of an option kept through later saves,
/// so its date is when the option was chosen), or when they joined the club in that time. A member
/// is <b>engaged</b> when they visited the club (ClubVisits) or were checked in at the door of an
/// event that started (ClubEventRegistrations) in the last <see cref="EngagedDays"/> days, as the
/// audience's habits read them.
/// </para>
/// <para>
/// A club has hundreds of members, a few options each, and a few rounds an event, so the rows are
/// read once and put together here. Reads the workspace the request acts for (the query filters),
/// and says which in every query besides.
/// </para>
/// </remarks>
public sealed class ClubCircleService : IClubCircles
{
    /// <summary>The field the circles are of when no other is asked for.</summary>
    public const string DefaultField = "interests";

    public const int NewDays = 30;
    public const int EngagedDays = 90;

    /// <summary>How far back a circle member's events attended are counted.</summary>
    public const int AttendedMonths = 6;

    private const int MaxKeyLength = 100;
    private const string ActiveStatus = "Active";

    private readonly AppDbContext _db;

    public ClubCircleService(AppDbContext db) => _db = db;

    public async Task<Result<CirclesDto>> ListAsync(Guid organizationId, string? fieldKey, CancellationToken ct = default)
    {
        if (KeyOf(fieldKey) is not { } key) return FieldInvalid;
        var now = DateTime.UtcNow;
        var members = await CurrentMembersAsync(organizationId, ct);
        var definition = await FieldAsync(organizationId, key, ct);
        if (definition == null) return new CirclesDto(key, null, false, members.Count, members.Count, []);

        var holders = await HoldersAsync(organizationId, definition, members, ct);
        var engaged = await EngagedAsync(organizationId, now, ct);
        var events = await EventsHeldAsync(organizationId, key, ct);
        var options = CustomFieldValues.Options(definition);
        var circles = options
            .Select((option, order) =>
            {
                var held = holders.GetValueOrDefault(option) ?? new Dictionary<Guid, DateTime>();
                return (Order: order, Circle: new CircleDto(
                    option,
                    FamilyOf(definition, option),
                    held.Count,
                    held.Count(h => IsNew(members[h.Key], h.Value, now)),
                    held.Keys.Count(engaged.Contains),
                    events.Where(e => e.Options.Contains(option)).Select(e => e.EventId).Distinct().Count()));
            })
            // Largest first; circles of one size keep the order the club gave the options.
            .OrderByDescending(c => c.Circle.Members).ThenBy(c => c.Order)
            .Select(c => c.Circle)
            .ToList();
        var withSome = holders.Values.SelectMany(h => h.Keys).ToHashSet();
        return new CirclesDto(key, definition.Label, true, members.Count, members.Keys.Count(id => !withSome.Contains(id)), circles);
    }

    public async Task<Result<CircleDetailDto>> DetailAsync(Guid organizationId, string? fieldKey, string? option, CancellationToken ct = default)
    {
        if (KeyOf(fieldKey) is not { } key) return FieldInvalid;
        var asked = (option ?? "").Trim();
        if (asked.Length == 0) return new Error("Circles.Option", "Say which circle: the option of the field it is for.");
        var definition = await FieldAsync(organizationId, key, ct);
        // The option as the field writes it, matched ignoring case as the field matches values.
        var name = definition == null
            ? null
            : CustomFieldValues.Options(definition).FirstOrDefault(o => string.Equals(o, asked, StringComparison.OrdinalIgnoreCase));
        if (definition == null || name == null) return CircleNotFound;

        var now = DateTime.UtcNow;
        var members = await CurrentMembersAsync(organizationId, ct);
        var held = (await HoldersAsync(organizationId, definition, members, ct)).GetValueOrDefault(name) ?? new Dictionary<Guid, DateTime>();
        var ids = held.Keys.ToList();
        var engaged = await EngagedAsync(organizationId, now, ct);

        // Their latest visit, and the events they came to in the last months.
        var lastVisits = ids.Count == 0
            ? new Dictionary<Guid, DateTime>()
            : await _db.ClubVisits.AsNoTracking()
                .Where(v => v.OrganizationId == organizationId && ids.Contains(v.MemberId))
                .GroupBy(v => v.MemberId)
                .Select(g => new { MemberId = g.Key, Last = g.Max(v => v.VisitedAtUtc) })
                .ToDictionaryAsync(v => v.MemberId, v => v.Last, ct);
        var since = now.AddMonths(-AttendedMonths);
        var attended = ids.Count == 0
            ? new Dictionary<Guid, int>()
            : (await (from r in _db.ClubEventRegistrations.AsNoTracking()
                      join e in _db.ClubEvents.AsNoTracking() on r.EventId equals e.Id
                      where r.OrganizationId == organizationId && r.MemberId != null && ids.Contains(r.MemberId.Value)
                          && r.Status == RegistrationStatuses.CheckedIn && e.StartAtUtc >= since && e.StartAtUtc <= now
                      select new { MemberId = r.MemberId!.Value, r.EventId })
                    .Distinct()
                    .ToListAsync(ct))
                .GroupBy(a => a.MemberId)
                .ToDictionary(g => g.Key, g => g.Count());

        var people = ids
            .Select(id => members[id])
            .OrderBy(m => m.LastName, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.FirstName, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Id)
            .Select(m => new CircleMemberDto(
                m.Id, $"{m.FirstName} {m.LastName}".Trim(), m.Tier, m.Status, lastVisits.TryGetValue(m.Id, out var last) ? last : null,
                attended.GetValueOrDefault(m.Id)))
            .ToList();

        return new CircleDetailDto(
            key, definition.Label, name, FamilyOf(definition, name),
            held.Count(h => IsNew(members[h.Key], h.Value, now)), ids.Count(engaged.Contains),
            people, await EventsForAsync(organizationId, key, name, ct));
    }

    /// <summary>
    /// The family the club put an option in (the field's option groups: "Wine" in Lifestyle), for
    /// the page's headings; null for an option in no family, or a field without families.
    /// </summary>
    private static string? FamilyOf(CustomFieldDefinition definition, string option) =>
        CustomFieldOptionGroups.Read(definition)
            .FirstOrDefault(g => g.Options.Contains(option, StringComparer.OrdinalIgnoreCase))?.Name;

    // ── reading ──────────────────────────────────────────────────────────────

    private sealed record Person(Guid Id, string FirstName, string LastName, string Tier, string Status, DateTime JoinedAtUtc);

    /// <summary>An invitation round: its event, and the options of the field its audience chose.</summary>
    private sealed record Round(Guid SendId, Guid EventId, IReadOnlySet<string> Options);

    private static readonly Error FieldInvalid = new("Circles.Field", "That is not the key of a member field.");

    private static readonly Error CircleNotFound = new("Circles.NotFound",
        "There is no such circle: the field has no option of that name. It may have been renamed or taken off in Settings.");

    /// <summary>The field asked for, trimmed; "interests" when none; null when it cannot be a field's key.</summary>
    private static string? KeyOf(string? fieldKey)
    {
        var key = (fieldKey ?? "").Trim();
        if (key.Length == 0) return DefaultField;
        return key.Length > MaxKeyLength ? null : key;
    }

    private static bool IsNew(Person member, DateTime chosenAtUtc, DateTime now)
    {
        var since = now.AddDays(-NewDays);
        return chosenAtUtc >= since || (member.JoinedAtUtc >= since && member.JoinedAtUtc <= now);
    }

    private Task<CustomFieldDefinition?> FieldAsync(Guid organizationId, string key, CancellationToken ct) =>
        _db.CustomFieldDefinitions.AsNoTracking()
            .FirstOrDefaultAsync(d => d.OrganizationId == organizationId && d.EntityType == RecordTypes.Member && d.Key == key
                && d.Type == CustomFieldTypes.MultiSelect, ct);

    private async Task<Dictionary<Guid, Person>> CurrentMembersAsync(Guid organizationId, CancellationToken ct) =>
        await _db.ClubMembers.AsNoTracking()
            .Where(m => m.OrganizationId == organizationId && m.Status == ActiveStatus && m.ErasedAtUtc == null)
            .Select(m => new Person(m.Id, m.FirstName, m.LastName, m.Tier, m.Status, m.JoinedAtUtc))
            .ToDictionaryAsync(m => m.Id, ct);

    /// <summary>
    /// For each option of the field, the current members who hold it and when they chose it,
    /// keyed by the option as the field writes it. Values of options taken off the field since are left out.
    /// </summary>
    private async Task<Dictionary<string, Dictionary<Guid, DateTime>>> HoldersAsync(
        Guid organizationId, CustomFieldDefinition definition, IReadOnlyDictionary<Guid, Person> members, CancellationToken ct)
    {
        var fieldId = definition.Id;
        var rows = await _db.CustomFieldEntries.AsNoTracking()
            .Where(e => e.OrganizationId == organizationId && e.FieldId == fieldId && e.EntityType == RecordTypes.Member && e.TextKey != null)
            .Select(e => new { e.RecordId, e.TextKey, e.UpdatedAtUtc })
            .ToListAsync(ct);
        var options = CustomFieldValues.Options(definition);
        var byOption = new Dictionary<string, Dictionary<Guid, DateTime>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows.Where(r => members.ContainsKey(r.RecordId)))
        {
            var option = options.FirstOrDefault(o => string.Equals(o, row.TextKey, StringComparison.OrdinalIgnoreCase));
            if (option == null) continue;
            if (!byOption.TryGetValue(option, out var held)) byOption[option] = held = new Dictionary<Guid, DateTime>();
            // One row per option and member; were there two, the earlier choice is when they joined the circle.
            held[row.RecordId] = held.TryGetValue(row.RecordId, out var seen) && seen < row.UpdatedAtUtc ? seen : row.UpdatedAtUtc;
        }
        return byOption;
    }

    /// <summary>Members who visited the club, or were checked in at an event that started, in the last days.</summary>
    private async Task<HashSet<Guid>> EngagedAsync(Guid organizationId, DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-EngagedDays);
        var visited = await _db.ClubVisits.AsNoTracking()
            .Where(v => v.OrganizationId == organizationId && v.VisitedAtUtc >= since && v.VisitedAtUtc <= now)
            .Select(v => v.MemberId)
            .Distinct()
            .ToListAsync(ct);
        var came = await (from r in _db.ClubEventRegistrations.AsNoTracking()
                          join e in _db.ClubEvents.AsNoTracking() on r.EventId equals e.Id
                          where r.OrganizationId == organizationId && r.MemberId != null && r.Status == RegistrationStatuses.CheckedIn
                              && e.StartAtUtc >= since && e.StartAtUtc <= now
                          select r.MemberId!.Value)
            .Distinct()
            .ToListAsync(ct);
        return visited.Concat(came).ToHashSet();
    }

    /// <summary>The invitation rounds of events that are not cancelled whose audience chose any option of the field.</summary>
    private async Task<List<Round>> EventsHeldAsync(Guid organizationId, string key, CancellationToken ct)
    {
        var sends = await (from s in _db.ClubEventInvitationSends.AsNoTracking()
                           join e in _db.ClubEvents.AsNoTracking() on s.EventId equals e.Id
                           where s.OrganizationId == organizationId && e.Status != ClubEventStatuses.Cancelled
                           select new { s.Id, s.EventId, s.AudienceJson })
            .ToListAsync(ct);
        return sends
            .Select(s => new Round(s.Id, s.EventId, CircleAudience.OptionsChosen(s.AudienceJson, key)))
            .Where(r => r.Options.Count > 0)
            .ToList();
    }

    /// <summary>
    /// The events held for one circle, newest first: each with the members its rounds for the
    /// circle invited, and of those who has a seat and who came, from their latest place on the
    /// event's list (as the event's own invitations list reads it).
    /// </summary>
    private async Task<IReadOnlyList<CircleEventDto>> EventsForAsync(Guid organizationId, string key, string option, CancellationToken ct)
    {
        var rounds = (await EventsHeldAsync(organizationId, key, ct)).Where(r => r.Options.Contains(option)).ToList();
        if (rounds.Count == 0) return [];
        var sendIds = rounds.Select(r => r.SendId).ToList();
        var eventIds = rounds.Select(r => r.EventId).Distinct().ToList();
        var events = await _db.ClubEvents.AsNoTracking()
            .Where(e => e.OrganizationId == organizationId && eventIds.Contains(e.Id))
            .Select(e => new { e.Id, e.Name, e.StartAtUtc, e.Status })
            .ToListAsync(ct);
        var invited = await _db.ClubEventInvitations.AsNoTracking()
            .Where(i => i.OrganizationId == organizationId && sendIds.Contains(i.SendId))
            .Select(i => new { i.EventId, i.MemberId })
            .Distinct()
            .ToListAsync(ct);
        var places = await _db.ClubEventRegistrations.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId && eventIds.Contains(r.EventId) && r.MemberId != null)
            .Select(r => new { r.EventId, MemberId = r.MemberId!.Value, r.Status, r.RegisteredAtUtc, r.CreatedAtUtc, r.Id })
            .ToListAsync(ct);
        var latest = places
            .GroupBy(p => (p.EventId, p.MemberId))
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(p => p.RegisteredAtUtc).ThenByDescending(p => p.CreatedAtUtc).ThenByDescending(p => p.Id).First().Status);

        return events
            .OrderByDescending(e => e.StartAtUtc).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .Select(e =>
            {
                var who = invited.Where(i => i.EventId == e.Id).Select(i => i.MemberId).ToList();
                var statuses = who.Select(m => latest.TryGetValue((e.Id, m), out var s) ? s : null).ToList();
                return new CircleEventDto(
                    e.Id, e.Name, e.StartAtUtc, e.Status, who.Count,
                    statuses.Count(s => s is RegistrationStatuses.Reserved or RegistrationStatuses.CheckedIn or RegistrationStatuses.NoShow),
                    statuses.Count(s => s == RegistrationStatuses.CheckedIn));
            })
            .ToList();
    }
}
