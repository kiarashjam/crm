using ACI.Application.Common;
using ACI.Application.Configuration;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Assistant.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantClub"/>
/// <remarks>
/// Answers come from the services behind the club's pages, so that the two cannot disagree: what is free is
/// worked out by the rule a booking is checked against, a renewal's stage by the board. Only visits and who has
/// not made one, which have none, and company memberships and private events, whose services read the money of
/// each, are read here.
/// </remarks>
public sealed partial class AssistantClub : IAssistantClub
{
    /// <summary>What can be asked, and what each question takes beside a page.</summary>
    private static readonly Dictionary<string, string[]> Questions = new()
    {
        ["events"] = ["from", "to", "state"],
        ["event"] = ["id", "state"],
        ["spaces"] = [],
        ["free"] = ["day", "from", "to", "minutes", "people", "space"],
        ["bookings"] = ["from", "to", "space", "member", "state", "cancelled"],
        ["renewals"] = ["from", "to", "stage"],
        ["at_risk"] = ["state"],
        ["not_seen"] = ["since"],
        ["anniversaries"] = ["from", "to"],
        ["applications"] = ["from", "to", "state"],
        ["visits"] = ["from", "to", "member"],
        ["circles"] = ["circle"],
        ["company_memberships"] = ["from", "to", "state"],
        ["private_events"] = ["from", "to", "state"],
        ["counts"] = ["from", "to"],
    };

    /// <summary>Where somebody stands with an event, in the order they are listed: on its guest list, or only invited.</summary>
    private static readonly string[] GuestStates = ["Reserved", "Checked in", "Waitlisted", "No show", "Declined", "No answer", "Cancelled"];

    private readonly AppDbContext _db;
    private readonly IClubAssistantReads _club;
    private readonly IClubEvents _events;
    private readonly IEventInvitations _invitations;
    private readonly IClubReservations _reservations;
    private readonly IClubRenewals _renewals;
    private readonly IClubRetention _retention;
    private readonly IClubApplications _applications;
    private readonly IClubCircles _circles;
    private readonly IClubReports _reports;
    private readonly IPermissionService _permissions;
    private readonly EmailSettings _email;

    public AssistantClub(AppDbContext db, IClubAssistantReads club, IClubEvents events, IEventInvitations invitations,
        IClubReservations reservations, IClubRenewals renewals, IClubRetention retention, IClubApplications applications,
        IClubCircles circles, IClubReports reports, IPermissionService permissions, IOptions<EmailSettings> email)
    {
        _db = db;
        _club = club;
        _events = events;
        _invitations = invitations;
        _reservations = reservations;
        _renewals = renewals;
        _retention = retention;
        _applications = applications;
        _circles = circles;
        _reports = reports;
        _permissions = permissions;
        _email = email.Value;
    }

    public async Task<Result<object>> LookAsync(Guid organizationId, Guid userId, ClubQuestion question, CancellationToken ct = default)
    {
        if (LookInput.Choice("\"what\"", question.What ?? "", Questions.Keys, out var what) is { } unknown) return unknown;
        var takes = Questions[what!];
        if (Asked(question).Except(takes).FirstOrDefault() is { } stray)
            return DomainErrors.AssistantLook.Invalid($"\"{what}\" does not take \"{stray}\". It takes: {string.Join(", ", takes.Append("take").Append("page"))}.");
        var (_, zone) = await _club.WorkspaceAsync(organizationId, ct);
        return what switch
        {
            "events" => await EventsAsync(organizationId, question, zone, ct),
            "event" => await EventAsync(organizationId, question, ct),
            "spaces" => await SpacesAsync(organizationId, question, ct),
            "free" => await FreeAsync(organizationId, question, zone, ct),
            "bookings" => await BookingsAsync(organizationId, userId, question, zone, ct),
            "renewals" => await RenewalsAsync(organizationId, userId, question, zone, ct),
            "at_risk" => await AtRiskAsync(organizationId, question, zone, ct),
            "not_seen" => await NotSeenAsync(organizationId, question, zone, ct),
            "anniversaries" => await AnniversariesAsync(organizationId, question, zone, ct),
            "applications" => await ApplicationsAsync(organizationId, userId, question, zone, ct),
            "visits" => await VisitsAsync(organizationId, question, zone, ct),
            "circles" => await CirclesAsync(organizationId, question, zone, ct),
            "company_memberships" => await CompanyMembershipsAsync(organizationId, question, zone, ct),
            "private_events" => await PrivateEventsAsync(organizationId, userId, question, zone, ct),
            _ => await CountsAsync(organizationId, question, zone, ct),
        };
    }

    private async Task<bool> MayAsync(Guid organizationId, Guid userId, string permission, CancellationToken ct) =>
        (await _permissions.PermissionsAsync(userId, organizationId, ct)).Contains(permission);

    private static IEnumerable<string> Asked(ClubQuestion q)
    {
        if (q.Id != null) yield return "id";
        if (q.From != null) yield return "from";
        if (q.To != null) yield return "to";
        if (q.Day != null) yield return "day";
        if (q.Since != null) yield return "since";
        if (q.State != null) yield return "state";
        if (q.Stage != null) yield return "stage";
        if (q.Cancelled != null) yield return "cancelled";
        if (q.Space != null) yield return "space";
        if (q.Member != null) yield return "member";
        if (q.Circle != null) yield return "circle";
        if (q.Minutes != null) yield return "minutes";
        if (q.People != null) yield return "people";
    }

    // ── events ───────────────────────────────────────────────────────────────

    private async Task<Result<object>> EventsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of an event", question.State, ClubEventStatuses.All, out var state) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to) is { } wrong) return wrong;
        var events = (await _events.ListAsync(organizationId, ct))
            .Where(e => e.EndAtUtc > from && (to == null || e.StartAtUtc < to) && (state == null || e.Status == state))
            .OrderBy(e => e.StartAtUtc).ThenBy(e => e.Id)
            .Select(ToLook).ToList();
        return Page(question, events, e => e.State) with { From = from, To = to };
    }

    private async Task<Result<object>> EventAsync(Guid organizationId, ClubQuestion question, CancellationToken ct)
    {
        if (question.Id is not Guid id) return DomainErrors.AssistantLook.Invalid("Say which event: its \"id\", as \"events\" gives it.");
        if (LookInput.Choice("state of a guest", question.State, GuestStates, out var state) is { } unknown) return unknown;
        var found = await _events.GetAsync(organizationId, id, ct);
        if (!found.IsSuccess) return found.Error;
        var ev = found.Value;
        var invited = (await _invitations.ListAsync(organizationId, id, ct)).Value.Invitations.ToDictionary(i => i.MemberId);
        var list = (await _events.RegistrationsAsync(organizationId, id, ct)).Value;
        // A place a member gave back is told once: by the place they took since, or beside their invitation, which does not say when.
        var elsewhere = list.Where(r => r.Status != RegistrationStatuses.Cancelled).Select(r => r.MemberId).OfType<Guid>().Concat(invited.Keys).ToHashSet();
        var givenBack = list.Where(r => r.Status == RegistrationStatuses.Cancelled).ToLookup(r => r.MemberId);
        var people = list
            .Where(r => r.Status != RegistrationStatuses.Cancelled || r.MemberId is not Guid member || !elsewhere.Contains(member))
            .Select(ClubGuestLook.Of)
            .Concat(invited.Values
                .Where(i => i.State is InvitationStates.Declined or InvitationStates.NoAnswer or InvitationStates.Cancelled)
                .Select(i =>
                {
                    var last = givenBack[i.MemberId].MaxBy(r => r.CancelledAtUtc);
                    // Whom the club put on the list has not answered, and still gave a place back. One from before the invitation is over.
                    var cancelled = i.State == InvitationStates.Cancelled || (i.State == InvitationStates.NoAnswer && last?.CancelledAtUtc > i.InvitedAtUtc);
                    return new ClubGuestLook(null, i.MemberName, i.MemberId, LookInput.Plain(cancelled ? InvitationStates.Cancelled : i.State), null, null, i.InvitedAtUtc, null).GivenBack(cancelled ? last : null);
                }))
            .Where(p => state == null || p.State == state)
            .OrderBy(p => Array.IndexOf(GuestStates, p.State)).ThenBy(p => p.WaitingPlace)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ThenBy(p => p.Id ?? p.MemberId).ToList();
        var over = ev.EndAtUtc <= DateTime.UtcNow || ev.Status is ClubEventStatuses.Cancelled or ClubEventStatuses.Completed;
        var expected = over ? null : (await _invitations.ExpectedAttendanceAsync(organizationId, id, ct)).GetValueOrDefault();
        var page = Page(question, people, p => p.State);
        return new ClubEventPeople(page.Total, page.Page, page.Items, ToLook(ev) with { LocationHolds = await PlaceHoldsAsync(_db, organizationId, ev.Location, ct) }, Start(ev.Description, 600), expected?.Expected, ev.UnnamedSeats, invited.Count, _email.CanSend) { Groups = page.Groups };
    }

    /// <summary>How many people the space holds that an event is in; null when that is none of the club's, or not clear.</summary>
    internal static async Task<int?> PlaceHoldsAsync(AppDbContext db, Guid organizationId, string? place, CancellationToken ct)
    {
        var spaces = (await db.ClubResources.AsNoTracking().Where(s => s.OrganizationId == organizationId).Select(s => new { s.Name, s.Capacity }).ToListAsync(ct)).Where(s => LookText.SamePlace(place, s.Name)).ToList();
        return spaces.Count == 1 ? spaces[0].Capacity : null;
    }

    private static ClubEventLook ToLook(ClubEventDto e) => new(
        e.Id, e.Name, LookInput.Plain(e.Status), e.StartAtUtc, e.EndAtUtc, e.Location, LookInput.Plain(e.Visibility),
        e.Capacity > 0 ? e.Capacity : null, e.RegisteredCount, e.SeatsLeft, e.WaitlistCount, e.MemberPrice, e.GuestPrice, e.Currency);

    // ── spaces and bookings ──────────────────────────────────────────────────

    private async Task<Result<object>> SpacesAsync(Guid organizationId, ClubQuestion question, CancellationToken ct) =>
        Page(question, (await _reservations.ResourcesAsync(organizationId, ct)).Select(s => new ClubSpaceLook(
            s.Id, s.Name, s.Kind, s.Capacity, s.BookingMode == BookingModes.Shared, s.Active, s.DepositAmount, s.NoShowFee, s.Currency, Start(s.Description, 600))).ToList());

    private async Task<Result<object>> FreeAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (question.Day != null && (question.From ?? question.To) != null) return DomainErrors.AssistantLook.Invalid("Give a \"day\", or \"from\" and \"to\", not both.");
        // One end alone means the day it is on.
        var start = question.Day ?? question.From;
        if (LookInput.Period(start, question.Day ?? question.To, zone, out var from, out var to) is { } wrong) return wrong;
        to ??= RegionalSettings.StartOfDayUtc(RegionalSettings.TodayIn(zone, from).AddDays(1), zone);
        // The club would book a time that is over; nobody who asks what is free means one.
        var now = DateTime.UtcNow;
        if (from < now) from = now.AddTicks(TimeSpan.TicksPerMinute - now.Ticks % TimeSpan.TicksPerMinute);
        if (to <= from) return DomainErrors.AssistantLook.Invalid("That time is over. Ask for one from now on.");
        var time = to.Value - from;
        if (ByTheClock(from, to.Value, zone) > TimeSpan.FromDays(14)) return DomainErrors.AssistantLook.Invalid("Ask for at most 14 days at a time.");
        var people = question.People ?? 1;
        if (people is < 1 or > 10_000) return DomainErrors.Reservation.PartyInvalid;
        var minutes = question.Minutes ?? Math.Min(60, (int)time.TotalMinutes);
        if (minutes < 1 || minutes > time.TotalMinutes) return DomainErrors.AssistantLook.Invalid($"\"minutes\" is from 1 to the {(int)time.TotalMinutes} minutes of the time asked for.");

        var spaces = await _reservations.FreeAsync(organizationId, from, to.Value, people, minutes, ct);
        if (Meant(question.Space, spaces.Select(s => s.Resource).ToList(), out var meant) is { } unknown) return unknown;
        var asked = spaces.Where(s => meant?.Contains(s.Resource.Id) != false).ToList();
        var free = asked
            .SelectMany(s => s.Free.Select(f =>
            {
                int? there = s.Resource.BookingMode == BookingModes.Shared ? f.MostThere : null;
                return new ClubFreeLook(s.Resource.Id, s.Resource.Name, s.Resource.Kind, f.FromUtc, f.ToUtc, f.Before.Select(ClubHeldLook.Of).ToList(), f.After.Select(ClubHeldLook.Of).ToList(),
                    s.Resource.Capacity, there, s.Resource.Capacity - there, s.Resource.DepositAmount, s.Resource.Currency);
            }))
            .OrderBy(f => f.From).ToList();
        var page = Page(question, free);
        return new ClubFreePage(page.Total, page.Page, page.Items, people, minutes,
            asked.Where(s => s.Free.Count == 0).Select(s => new ClubNotFree(s.Resource.Id, s.Resource.Name, s.Refusal!)).ToList()) { From = from, To = to };
    }

    private async Task<Result<object>> BookingsAsync(Guid organizationId, Guid userId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of a booking", question.State, ReservationStatuses.All, out var state) is { } unknown) return unknown;
        var cancelled = question.Cancelled == true;
        if (cancelled && state is not (null or ReservationStatuses.Cancelled)) return DomainErrors.AssistantLook.Invalid("\"cancelled\" lists the bookings that were cancelled, and takes no other state.");
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to) is { } wrong) return wrong;
        if (Meant(question.Space, question.Space == null ? [] : await _reservations.ResourcesAsync(organizationId, ct), out var spaces) is { } noSpace) return noSpace;
        if (question.Member is Guid member && await _club.MemberRefAsync(organizationId, member, ct) == null) return DomainErrors.Club.MemberNotFound;
        var asked = cancelled ? new ReservationQuery { MemberId = question.Member, CancelledFromUtc = from, CancelledToUtc = to } : new ReservationQuery { MemberId = question.Member, FromUtc = from, ToUtc = to };
        // As in the news, a space that a private event gave back is no booking that somebody cancelled.
        var all = (await _reservations.ReservationsAsync(organizationId, asked, ct)).Where(b => spaces?.Contains(b.ResourceId) != false && !(cancelled && b.PrivateEventId != null))
            .OrderByDescending(b => cancelled ? b.CancelledAtUtc : null).ThenBy(b => b.StartAtUtc).ThenBy(b => b.Id).ToList();
        var bookings = all.Where(b => state == null || b.Status == state).ToList();
        var hired = bookings.Select(b => b.PrivateEventId).OfType<Guid>().Distinct().ToList();
        // A space held for a private event is held for as many as it takes, whoever comes.
        var expected = await _db.ClubPrivateEvents.Where(e => hired.Contains(e.Id)).ToDictionaryAsync(e => e.Id, e => e.GuestCount, ct);
        var page = Page(question, bookings.Select(b => ClubBookingLook.Of(b) with { People = b.PrivateEventId is Guid e && expected.TryGetValue(e, out var people) ? people : b.PartySize }).ToList(), b => b.State);
        var days = !cancelled && question.Member == null && to is DateTime end && ByTheClock(from, end, zone) < TimeSpan.FromDays(MostDays + 1)
            ? await DaysAsync(organizationId, all, from, end, withEvents: question.Space == null, zone, ct) : null;
        return new ClubBookingPage(page.Total, page.Page, page.Items, await MayAsync(organizationId, userId, MemberPermissions.FrontDesk, ct), days) { Groups = page.Groups, From = from, To = to };
    }

    /// <summary>The longest time that is added up by day.</summary>
    private const int MostDays = 31;

    /// <summary>How long a time is by the club's clock: a day on which the clocks change has 23 or 25 hours, and counts as one.</summary>
    private static TimeSpan ByTheClock(DateTime from, DateTime to, TimeZoneInfo zone) => TimeZoneInfo.ConvertTimeFromUtc(LookText.Utc(to), zone) - TimeZoneInfo.ConvertTimeFromUtc(LookText.Utc(from), zone);

    private const string Tables = "Dining"; // of the kinds of spaces (ResourceKinds)

    private async Task<IReadOnlyList<ClubDayLook>> DaysAsync(
        Guid organizationId, IReadOnlyList<ReservationDto> bookings, DateTime from, DateTime to, bool withEvents, TimeZoneInfo zone, CancellationToken ct)
    {
        var kinds = (await _reservations.ResourcesAsync(organizationId, ct)).ToDictionary(s => s.Id, s => s.Kind);
        // A table of the night before that ended after midnight belongs to that night.
        var come = bookings.Where(b => b.StartAtUtc >= from && b.PrivateEventId == null && b.Status is not (ReservationStatuses.Cancelled or ReservationStatuses.NoShow)).ToLookup(b => RegionalSettings.TodayIn(zone, b.StartAtUtc));
        List<ClubDayEventLook> events = [];
        if (withEvents)
        {
            events.AddRange((await _events.ListAsync(organizationId, ct))
                .Where(e => e.StartAtUtc >= from && e.StartAtUtc < to && e.Status is ClubEventStatuses.Published or ClubEventStatuses.Completed)
                .Select(e => new ClubDayEventLook(e.Name, e.StartAtUtc, e.EndAtUtc, e.RegisteredCount, e.WaitlistCount, false, LookInput.Plain(e.Status))));
            events.AddRange((await _db.ClubPrivateEvents.Where(e => e.OrganizationId == organizationId && e.StartAtUtc >= from && e.StartAtUtc < to && e.Status != PrivateEventStatuses.Cancelled).ToListAsync(ct))
                .Select(e => new ClubDayEventLook(e.Title, e.StartAtUtc, e.EndAtUtc, e.GuestCount, 0, true, LookInput.Plain(e.Status))));
        }
        var on = events.OrderBy(e => e.Starts).ToLookup(e => RegionalSettings.TodayIn(zone, e.Starts));
        return come.Select(d => d.Key).Union(on.Select(d => d.Key)).Order().Select(day =>
        {
            var tables = come[day].Where(b => kinds.GetValueOrDefault(b.ResourceId) == Tables).Select(b => (Hour: TimeZoneInfo.ConvertTimeFromUtc(LookText.Utc(b.StartAtUtc), zone).Hour, b.PartySize, b.Status)).ToList();
            return new ClubDayLook(day,
                tables.Where(t => t.Hour < 11).Sum(t => t.PartySize), tables.Where(t => t.Hour is >= 11 and < 16).Sum(t => t.PartySize), tables.Where(t => t.Hour >= 16).Sum(t => t.PartySize),
                tables.Where(t => t.Status == ReservationStatuses.Pending).Sum(t => t.PartySize),
                come[day].Where(b => kinds.GetValueOrDefault(b.ResourceId) != Tables).GroupBy(b => kinds.GetValueOrDefault(b.ResourceId) ?? "Other")
                    .Select(g => new LookGroup(g.Key, g.Sum(b => b.PartySize))).OrderBy(g => g.Key, StringComparer.Ordinal).ToList(),
                on[day].ToList());
        }).ToList();
    }

    /// <summary>The spaces meant by an id or a name, or else by a part of a name, as the search reads it; null when none was asked for.</summary>
    private static Error? Meant(string? asked, IReadOnlyList<ClubResourceDto> spaces, out IReadOnlySet<Guid>? meant)
    {
        meant = asked == null ? null : spaces.Where(s => Guid.TryParse(asked, out var id) ? s.Id == id : LookInput.Same(s.Name, asked)).Select(s => s.Id).ToHashSet();
        if (meant is not { Count: 0 }) return null;
        var names = new SearchIndex(spaces.Select(s => new SearchRecord(LookKinds.Space, s.Id.ToString(), s.Name, null, [new SearchField("name", s.Name, 1)])).ToList());
        meant = names.Fitting([asked!]).Select(Guid.Parse).ToHashSet();
        return meant.Count == 0 ? DomainErrors.AssistantLook.UnknownChoice("space", asked!, spaces.Select(s => s.Name)) : null;
    }

    // ── renewals ─────────────────────────────────────────────────────────────

    private async Task<Result<object>> RenewalsAsync(Guid organizationId, Guid userId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("stage of a renewal", question.Stage, RenewalStages.All, out var stage) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to) is { } wrong) return wrong;
        var now = DateTime.UtcNow;
        var end = to ?? now.AddDays(60);
        // The board counts whole days from this moment, ahead and back.
        var board = await _renewals.BoardAsync(organizationId, userId, new RenewalBoardQuery(
            Math.Max(1, (int)Math.Ceiling((end - now).TotalDays)), Math.Max(0, (int)Math.Ceiling((now - from).TotalDays))), ct);
        if (!board.IsSuccess) return board.Error;
        var cards = board.Value.Columns.SelectMany(c => c.Cards)
            .Where(c => c.EndsAtUtc >= from && c.EndsAtUtc < end && (stage == null || c.Stage == stage))
            .OrderBy(c => c.EndsAtUtc).ThenBy(c => c.Name).ThenBy(c => c.MemberId).ThenBy(c => c.SubscriptionId).ToList();
        // The board names whoever set a stage only within a sentence, and the card of a renewed membership keeps its old end.
        var versions = cards.Where(c => c.StageSetByHand).Select(c => c.Version).OfType<Guid>().ToList();
        var marks = (await _db.ClubRenewals.AsNoTracking().Where(r => r.OrganizationId == organizationId && versions.Contains(r.Version))
            .Select(r => new { r.MemberId, r.Version, r.Stage, r.StageSetByName, r.StageSetAtUtc }).ToListAsync(ct)).ToLookup(r => (r.MemberId, (Guid?)r.Version, r.Stage));
        var renewed = cards.Where(c => c.Stage == RenewalStages.Renewed && c.Source == RenewalSources.Membership).Select(c => c.MemberId).ToList();
        var endsNow = await _db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId && renewed.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.RenewsAtUtc, ct);
        var renewals = cards.Select(c =>
        {
            // Whoever marked somebody as contacted did not renew them: a mark that the records overrule is not the stage.
            var mark = c.StageSetByHand ? marks[(c.MemberId, c.Version, c.Stage)].FirstOrDefault() : null;
            // Of two renewals the earlier one has its own new end: that of the member is the latest.
            DateTime? until = c.Stage == RenewalStages.Renewed && c.Source == RenewalSources.Membership ? c.RenewedUntilUtc ?? endsNow[c.MemberId] : null;
            return new ClubRenewalLook(
                c.MemberId, c.Name, c.Tier, c.MemberStatus, c.Source, c.SubscriptionId, c.SubscriptionName, RegionalSettings.TodayIn(zone, c.EndsAtUtc), c.EndsAtUtc, c.DaysLeft,
                until > c.EndsAtUtc ? RegionalSettings.TodayIn(zone, until.Value) : null,
                LookInput.Plain(c.Stage), mark != null, mark?.StageSetByName, mark?.StageSetAtUtc, c.OwnerName, c.LastContactAtUtc, InTouch(c.LastContactKind), c.Note != null, c.Version);
        }).ToList();
        return Page(question, renewals, r => r.Stage) with { From = from, To = end };
    }

    private static string? InTouch(string? kind) => kind switch
    {
        null => null,
        "message" => "a message to them",
        "activity" => "a call, a meeting or an e-mail",
        _ => "marked as contacted on the board",
    };

    // ── answers ──────────────────────────────────────────────────────────────

    private static LookPage<T> Page<T>(ClubQuestion question, IReadOnlyList<T> all, Func<T, string>? state = null)
    {
        var (skip, take, page) = LookInput.Paging(question.Take, question.Page);
        return new LookPage<T>(all.Count, page, all.Skip(skip).Take(take).ToList())
        {
            Groups = state == null ? null : all.GroupBy(state).Select(g => new LookGroup(g.Key, g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Key).ToList(),
        };
    }

    private static string? Start(string? text, int most) => text?.Length > most ? text[..most] + "…" : text;
}
