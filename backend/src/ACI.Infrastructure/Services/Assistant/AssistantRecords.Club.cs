using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Services.Retention;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>
/// The records of the Club module, without amounts, notes and how to reach a member. Where somebody would take
/// silence for "none" (a guest's e-mail, a fee, a menu, why a company does not renew), it is said that the app has one.
/// </summary>
public sealed partial class AssistantRecords
{
    private IQueryable<ClubMember> MembersIn(Asker who) =>
        _db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == who.Org && m.ErasedAtUtc == null);

    private async Task<Page?> MemberAsync(Guid id, Asker who, CancellationToken ct)
    {
        var m = await MembersIn(who).FirstOrDefaultAsync(x => x.Id == id, ct);
        if (m == null) return null;
        var page = new Page(LookKinds.Member, id, LookText.Join(" ", m.FirstName, m.LastName) ?? "", LookText.Words(m.Status));
        page.Fact("tier", m.Tier);
        page.Fact("joined", who.Day(m.JoinedAtUtc));
        page.Fact("starts", m.StartUndetermined ? "still to be decided" : who.Day(m.StartsOnUtc));
        // Of a membership that is over, the day it would have been renewed says nothing.
        if (m.Status is not ("Lapsed" or "Cancelled"))
            page.Fact("renews", RenewalMarks.Renews(m.RenewsAtUtc, await MembersIn(who).Where(x => x.Id == id).NotMarkedNotRenewing(_db).AnyAsync(ct), who.Zone));
        // Who is at risk is for whoever looks after members, as the list of them is.
        if (m.Status == "Active")
            page.Fact("riskOfLeaving", (await _permissions.PermissionsAsync(who.UserId, who.Org, ct)).Contains(MemberPermissions.ClubMembers)
                ? LookText.Words(await _db.ClubMemberRisks.AsNoTracking().Where(r => r.OrganizationId == who.Org && r.MemberId == id && (r.Level == RiskLevels.AtRisk || r.Level == RiskLevels.Watch)).Select(r => r.Level).FirstOrDefaultAsync(ct))
                : "not shown to this person");
        page.Fact("language", m.PreferredLanguage);
        page.Fact("circles", await CirclesAsync(id, who, ct));
        page.KeepInTheApp(m.Email, m.Phone);
        // Their seat ends with the membership of the company, whatever day stands above.
        if (await (
            from n in _db.ClubCorporateNominees.AsNoTracking()
            join c in _db.ClubCorporateMemberships.AsNoTracking() on n.CorporateMembershipId equals c.Id
            where n.OrganizationId == who.Org && n.MemberId == id && n.RemovedAtUtc == null && c.Status == CorporateMembershipStatuses.Active
            select new { c.CompanyName, c.RenewsAtUtc, c.NotRenewing }).FirstOrDefaultAsync(ct) is { } seat)
            page.Fact("throughCompany", $"{seat.CompanyName}, whose membership renews: {RenewalMarks.Renews(seat.RenewsAtUtc, !seat.NotRenewing, who.Zone)}");

        // Members have no timeline of their own: a call with one is noted on their contact.
        await ContactsAsync(page, c => c.Id == m.ContactId, who, ct);
        await LeadsAsync(page, l => l.Id == m.LeadId, who, ct);
        await DealsAsync(page, d => d.Id == m.DealId, who, ct);
        await MembersAsync(page, x => x.Id == m.ReferredByMemberId, who, ct, _ => "introduced them");
        var now = DateTime.UtcNow;
        await BookingsAsync(page, b => b.MemberId == id && b.EndAtUtc >= now && ReservationStatuses.Holding.Contains(b.Status), who, ct, sayNext: true);
        await PastBookingsAsync(page, id, now, who, ct);
        await SignUpsAsync(page, id, now, who, ct);
        await VisitsAsync(page, id, who, ct);
        // A task has no member of its own: the ones that CadenceE makes for a member at risk have the name in the title, and of
        // the others ("Invite them for a coffee") only the rule that made them knows whom they are about.
        var name = $"{m.FirstName} {m.LastName}";
        var named = !string.IsNullOrWhiteSpace(m.FirstName) && !string.IsNullOrWhiteSpace(m.LastName);
        var made = await _db.ClubMemberRisks.AsNoTracking().Where(r => r.OrganizationId == who.Org && r.MemberId == id && r.SaveTaskId != null).Select(r => r.SaveTaskId!.Value).ToListAsync(ct);
        made.AddRange(await _db.AutomationRuns.AsNoTracking().Where(r => r.OrganizationId == who.Org && r.MemberId == id)
            .Join(_db.AutomationRunSteps.Where(s => s.TaskId != null), r => r.Id, s => s.RunId, (_, s) => s.TaskId!.Value).ToListAsync(ct));
        await TasksAsync(page, t => (m.ContactId != null && t.ContactId == m.ContactId) || (named && t.Title.Contains(name)) || made.Contains(t.Id), who, ct);
        return page;
    }

    /// <summary>The circles the member is in: what they chose of the club's interests (ClubCircleService).</summary>
    private async Task<List<string>> CirclesAsync(Guid memberId, Asker who, CancellationToken ct)
    {
        var field = (await _fields.ListDefinitionsAsync(who.UserId, who.Org, RecordTypes.Member, ct)).FirstOrDefault(f => f.Key == ClubCircleService.DefaultField);
        if (field == null) return [];
        var chosen = (await _fields.EntriesAsync(RecordTypes.Member, [memberId], ct)).Where(e => e.FieldId == field.Id).Select(e => e.TextValue);
        return CustomFieldValues.Options(field).Where(o => chosen.Contains(o, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>The bookings that are over, and what became of each: whoever came to one was here, visit or not.</summary>
    private async Task PastBookingsAsync(Page page, Guid memberId, DateTime now, Asker who, CancellationToken ct)
    {
        var past = _db.ClubReservations.AsNoTracking().Where(b => b.OrganizationId == who.Org && b.MemberId == memberId && b.EndAtUtc < now);
        var last = await past.OrderByDescending(b => b.StartAtUtc).Take(Page.MaxHistory).Select(b => new { b.Id, b.ResourceName, b.PartySize, b.StartAtUtc, b.Status }).ToListAsync(ct);
        page.Happened(last.Select(b => new LookHistoryDto(LookText.Utc(b.StartAtUtc), "booking", null,
                LookText.Join(", ", b.ResourceName, LookText.Count(b.PartySize, "person", "people"), BecameOf(b.Status)), Kind: LookKinds.Booking, Id: b.Id)),
            last.Count < Page.MaxHistory ? 0 : await past.CountAsync(ct) - last.Count);
    }

    /// <summary>What became of a booking or a place at an event that is over; null when they came.</summary>
    private static string? BecameOf(string status) => status switch
    {
        ReservationStatuses.CheckedIn or ReservationStatuses.Completed => null,
        ReservationStatuses.NoShow => "did not come",
        ReservationStatuses.Pending or ReservationStatuses.Confirmed or RegistrationStatuses.Reserved => "nobody marked whether they came",
        RegistrationStatuses.Waitlisted => "stayed on the waiting list",
        _ => LookText.Words(status)?.ToLowerInvariant(),
    };

    /// <summary>The events they are down for are related to them, those that are over are history.</summary>
    private async Task SignUpsAsync(Page page, Guid memberId, DateTime now, Asker who, CancellationToken ct)
    {
        var all = await (
            from r in _db.ClubEventRegistrations.AsNoTracking()
            join e in _db.ClubEvents.AsNoTracking() on r.EventId equals e.Id
            where r.OrganizationId == who.Org && r.MemberId == memberId
                && (r.Status == RegistrationStatuses.CheckedIn || (e.Status != ClubEventStatuses.Cancelled && (e.EndAtUtc < now || r.Status != RegistrationStatuses.Cancelled)))
            orderby e.StartAtUtc
            select new { e.Id, e.Name, e.StartAtUtc, r.Status, r.CheckedInAtUtc, IsHistory = r.Status == RegistrationStatuses.CheckedIn || e.EndAtUtc < now }).ToListAsync(ct);
        page.Fact("nextEvents", all.Where(e => !e.IsHistory).Take(3)
            .Select(e => new { eventId = e.Id, name = e.Name, starts = LookText.Utc(e.StartAtUtc), state = LookText.Words(e.Status) }).ToList());
        foreach (var e in all)
            if (e.IsHistory) page.Happened(e.CheckedInAtUtc ?? e.StartAtUtc, "event", null, LookText.Join(", ", e.Name, BecameOf(e.Status)), LookKinds.Event, e.Id);
            else page.Relate(LookKinds.Event, e.Id, e.Name, LookText.Join(", ", who.Time(e.StartAtUtc), LookText.Words(e.Status)), e.StartAtUtc);
    }

    private async Task VisitsAsync(Page page, Guid memberId, Asker who, CancellationToken ct)
    {
        var visits = _db.ClubVisits.AsNoTracking().Where(v => v.OrganizationId == who.Org && v.MemberId == memberId);
        var last = await visits.OrderByDescending(v => v.VisitedAtUtc).Take(Page.MaxHistory).Select(v => new { v.VisitedAtUtc, v.Venue, v.GuestCount }).ToListAsync(ct);
        var seen = last.FirstOrDefault()?.VisitedAtUtc;
        page.Fact("lastVisit", seen);
        page.Fact("cameSince", (await CameToo.SinceAsync(_db, who.Org, new Dictionary<Guid, DateTime?> { [memberId] = seen }, who.Zone, ct)).GetValueOrDefault(memberId)?.ToString());
        page.Happened(
            last.Select(v => new LookHistoryDto(LookText.Utc(v.VisitedAtUtc), "visit", null, LookText.Join(", ", v.Venue, v.GuestCount > 0 ? $"with {LookText.Count(v.GuestCount, "guest", "guests")}" : null))),
            last.Count < Page.MaxHistory ? 0 : await visits.CountAsync(ct) - last.Count);
    }

    private async Task<Page?> ApplicantAsync(Guid id, Asker who, CancellationToken ct)
    {
        var a = await _db.ClubApplications.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == who.Org, ct);
        if (a == null) return null;
        var page = new Page(LookKinds.Applicant, id, LookText.Join(" ", a.FirstName, a.LastName) ?? "", LookText.Words(a.Status)) { Version = a.Version };
        // Once they are a member, how to reach them stays in the app.
        if (a.MemberId == null) page.Reach(a.Email, a.Phone);
        else page.KeepInTheApp(a.Email, a.Phone);
        page.Fact("tier", a.RequestedTier);
        page.Fact("applied", who.Day(a.SubmittedAtUtc));
        var waits = ApplicationStatuses.ToDecide.Contains(a.Status);
        page.Fact("waitingDays", waits ? LookText.DaysSince(a.SubmittedAtUtc, who.Zone) : null);
        // One that was opened again keeps the day of its first answer, and waits for a new one.
        page.Fact(waits ? "answeredBefore" : "decided", who.Day(a.ReviewedAtUtc));
        page.Fact(waits ? "answeredBeforeBy" : "decidedBy", await NameAsync(a.ReviewedByUserId, ct));
        page.Fact("language", a.Language);
        page.Stranger("reasonForJoining", a.ReasonForJoining);
        page.Stranger("occupation", a.Occupation);
        page.Stranger("introducedBy", a.ReferredByName);
        await LeadsAsync(page, l => l.Id == a.LeadId, who, ct);
        await ContactsAsync(page, c => c.Id == a.ContactId, who, ct);
        await ContractsAsync(page, c => c.Id == a.ContractId, who, ct);
        await MembersAsync(page, m => m.Id == a.MemberId || m.Id == a.ProposerMemberId || m.Id == a.SeconderMemberId || m.Id == a.ReferredByMemberId, who, ct,
            m => m == a.MemberId ? "the member they became" : m == a.ProposerMemberId ? "proposes them" : m == a.SeconderMemberId ? "seconds them" : "introduced them");
        return page;
    }

    private async Task<Page?> EventAsync(Guid id, Asker who, CancellationToken ct)
    {
        var e = await _db.ClubEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == who.Org, ct);
        if (e == null) return null;
        var signUps = await _db.ClubEventRegistrations.AsNoTracking()
            .Where(r => r.OrganizationId == who.Org && r.EventId == id && r.Status != RegistrationStatuses.Cancelled)
            .OrderBy(r => r.RegisteredAtUtc).ThenBy(r => r.CreatedAtUtc).ThenBy(r => r.Id)
            .Select(r => new { r.MemberId, r.Name, r.Status, r.RegisteredAtUtc, r.HostName, HasEmail = r.Email != null && r.Email != "" }).ToListAsync(ct);
        var taken = signUps.Count(r => RegistrationStatuses.HoldsSeat(r.Status)) + e.UnnamedSeats;
        var page = new Page(LookKinds.Event, id, e.Name, LookText.Words(e.Status));
        page.Fact("starts", e.StartAtUtc);
        page.Fact("ends", e.EndAtUtc);
        page.Fact("place", e.Location);
        page.Fact("placeHolds", await AssistantClub.PlaceHoldsAsync(_db, who.Org, e.Location, ct));
        page.Fact("about", LookText.Clip(e.Description));
        page.Fact("openTo", LookText.Words(e.Visibility));
        page.Fact("seats", e.Capacity == 0 ? "no limit" : e.Capacity);
        page.Fact("taken", taken);
        page.Fact("free", e.Capacity == 0 ? null : Math.Max(0, e.Capacity - taken));
        page.Fact("waiting", signUps.Count(r => r.Status == RegistrationStatuses.Waitlisted) + e.UnnamedWaitlist);
        if (e.StartAtUtc <= DateTime.UtcNow) page.Fact("came", Came(signUps.Count(r => r.Status == RegistrationStatuses.CheckedIn)));
        // The waiting list is served in the order people signed up. Guests have no page of their own: what there is to say of them stands here.
        var place = 0;
        var guests = new List<string>();
        foreach (var r in signUps)
        {
            var stands = r.Status == RegistrationStatuses.Waitlisted ? $"number {++place} on the waiting list" : LookText.Words(r.Status);
            if (r.MemberId is Guid member) page.Relate(LookKinds.Member, member, r.Name, stands, r.RegisteredAtUtc);
            else guests.Add(LookText.Join(", ", r.Name, stands, r.HostName == null ? null : $"guest of {r.HostName}", r.HasEmail ? null : "no e-mail entered")!);
        }
        page.List("guests", guests);
        return page;
    }

    /// <summary>At many events nobody ticks the guests off, and "0" would say that nobody came.</summary>
    private static object Came(int tickedOff) => tickedOff > 0 ? tickedOff : "nobody was ticked off, which need not mean that nobody came";

    private async Task<Page?> PrivateEventAsync(Guid id, Asker who, CancellationToken ct)
    {
        var e = await _db.ClubPrivateEvents.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == who.Org, ct);
        if (e == null) return null;
        var guests = await _db.ClubPrivateEventGuests.AsNoTracking().Where(g => g.OrganizationId == who.Org && g.PrivateEventId == id)
            .OrderBy(g => g.Name).Select(g => new { g.Name, g.CheckedInAtUtc }).ToListAsync(ct);
        var page = new Page(LookKinds.PrivateEvent, id, e.Title, LookText.Words(e.Status));
        page.Fact("starts", e.StartAtUtc);
        page.Fact("ends", e.EndAtUtc);
        page.Fact("guests", e.GuestCount);
        page.Fact("onTheList", guests.Count);
        if (e.StartAtUtc <= DateTime.UtcNow) page.Fact("came", Came(guests.Count(g => g.CheckedInAtUtc != null)));
        page.List("named", guests.Select(g => g.CheckedInAtUtc == null ? g.Name : $"{g.Name}, has come").ToList());
        var rooms = await (
            from b in _db.ClubReservations.AsNoTracking()
            join s in _db.ClubResources.AsNoTracking() on b.ResourceId equals s.Id
            where b.OrganizationId == who.Org && b.PrivateEventId == id && b.Status != ReservationStatuses.Cancelled
            select new { s.Id, s.Name, s.Capacity }).Distinct().ToListAsync(ct);
        page.List("rooms", rooms.Select(s => $"{s.Name}, holds {s.Capacity}").Order(StringComparer.Ordinal).ToList());
        if (rooms.Count > 0 && rooms.Sum(s => s.Capacity) is var holds && holds < e.GuestCount) page.Fact("careful", $"{e.GuestCount} guests are expected, and the rooms hold {holds}");
        page.Fact("menuEntered", await _db.ClubPrivateEventLines.AsNoTracking().AnyAsync(l => l.PrivateEventId == id, ct));
        page.Fact("depositAskedFor", e.DepositChargeId != null);
        page.Fact("remarkWritten", !string.IsNullOrWhiteSpace(e.Notes));
        page.Fact("created", who.Day(e.CreatedAtUtc));
        page.Fact("createdBy", e.CreatedByName);
        page.Fact("confirmed", who.Day(e.ConfirmedAtUtc));
        page.Fact("cancelled", who.Day(e.CancelledAtUtc));
        await CompaniesAsync(page, c => c.Id == e.CompanyId, who, ct);
        await ContactsAsync(page, c => c.Id == e.ContactId, who, ct);
        await DealsAsync(page, d => d.Id == e.DealId, who, ct);
        await ContractsAsync(page, c => c.Id == e.ContractId, who, ct);
        await BookingsAsync(page, b => b.PrivateEventId == id, who, ct);
        return page;
    }

    private async Task<Page?> BookingAsync(Guid id, Asker who, CancellationToken ct)
    {
        var b = await _db.ClubReservations.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == who.Org, ct);
        if (b == null) return null;
        var page = new Page(LookKinds.Booking, id, LookText.Join(", ", b.ResourceName, b.MemberName) ?? "", LookText.Words(b.Status)) { Version = b.Version };
        page.Fact("space", b.ResourceName);
        page.Fact("for", b.MemberName);
        page.Fact("starts", b.StartAtUtc);
        page.Fact("ends", b.EndAtUtc);
        // A room of a private event is booked for as many as it holds, whoever comes.
        page.Fact("people", await _db.ClubPrivateEvents.AsNoTracking().Where(e => e.OrganizationId == who.Org && e.Id == b.PrivateEventId).Select(e => (int?)e.GuestCount).FirstOrDefaultAsync(ct) ?? b.PartySize);
        page.Fact("created", who.Day(b.CreatedAtUtc));
        page.Fact("createdBy", b.CreatedByName);
        page.Fact("cancelled", who.Day(b.CancelledAtUtc));
        page.Fact("cancelledBy", b.CancelledByName);
        await MembersAsync(page, m => m.Id == b.MemberId, who, ct);
        await PrivateEventsAsync(page, e => e.Id == b.PrivateEventId, who, ct);
        page.Relate(LookKinds.Space, b.ResourceId, b.ResourceName, null, null);
        return page;
    }

    private async Task<Page?> SpaceAsync(Guid id, Asker who, CancellationToken ct)
    {
        var s = await _db.ClubResources.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == who.Org, ct);
        if (s == null) return null;
        var page = new Page(LookKinds.Space, id, s.Name, s.Active ? null : "Not in use");
        page.Fact("type", s.Kind);
        page.Fact("capacity", s.Capacity);
        page.Fact("about", LookText.Clip(s.Description));
        page.Fact("shared", s.BookingMode == BookingModes.Shared);
        page.Fact("deposit", s.DepositAmount > 0 ? LookText.Money(s.DepositAmount, s.Currency) : null);
        var now = DateTime.UtcNow;
        await BookingsAsync(page, b => b.ResourceId == id && b.EndAtUtc >= now && ReservationStatuses.Holding.Contains(b.Status), who, ct);
        return page;
    }

    // ── What hangs on a record ──────────────────────────────────────────────

    private async Task MembersAsync(Page page, Expression<Func<ClubMember, bool>> which, Asker who, CancellationToken ct, Func<Guid, string>? asWhat = null)
    {
        if (!who.Club) return;
        foreach (var m in await MembersIn(who).Where(which)
            .Select(m => new { m.Id, m.FirstName, m.LastName, m.Tier, m.Status, m.JoinedAtUtc }).ToListAsync(ct))
            page.Relate(LookKinds.Member, m.Id, LookText.Join(" ", m.FirstName, m.LastName) ?? "", LookText.Join(", ", asWhat?.Invoke(m.Id), m.Tier, LookText.Words(m.Status)), m.JoinedAtUtc);
    }

    private async Task ApplicantsAsync(Page page, Expression<Func<ClubApplication, bool>> which, Asker who, CancellationToken ct)
    {
        if (!who.Club) return;
        foreach (var a in await _db.ClubApplications.AsNoTracking().Where(a => a.OrganizationId == who.Org).Where(which)
            .Select(a => new { a.Id, a.FirstName, a.LastName, a.RequestedTier, a.Status, a.SubmittedAtUtc }).ToListAsync(ct))
            page.Relate(LookKinds.Applicant, a.Id, LookText.Join(" ", a.FirstName, a.LastName) ?? "", LookText.Join(", ", a.RequestedTier, LookText.Words(a.Status)), a.SubmittedAtUtc);
    }

    private async Task PrivateEventsAsync(Page page, Expression<Func<ClubPrivateEvent, bool>> which, Asker who, CancellationToken ct)
    {
        if (!who.Club) return;
        foreach (var e in await _db.ClubPrivateEvents.AsNoTracking().Where(e => e.OrganizationId == who.Org).Where(which)
            .Select(e => new { e.Id, e.Title, e.Status, e.StartAtUtc, e.GuestCount }).ToListAsync(ct))
            page.Relate(LookKinds.PrivateEvent, e.Id, e.Title, LookText.Join(", ", who.Time(e.StartAtUtc), LookText.Count(e.GuestCount, "guest", "guests"), LookText.Words(e.Status)), e.StartAtUtc);
    }

    private async Task BookingsAsync(Page page, Expression<Func<ClubReservation, bool>> which, Asker who, CancellationToken ct, bool sayNext = false)
    {
        var bookings = await _db.ClubReservations.AsNoTracking().Where(b => b.OrganizationId == who.Org).Where(which).OrderBy(b => b.StartAtUtc)
            .Select(b => new { b.Id, b.ResourceName, b.MemberName, b.StartAtUtc, b.PartySize, OfAnEvent = b.PrivateEventId != null, b.Status }).ToListAsync(ct);
        if (sayNext && bookings.FirstOrDefault() is { } next)
            page.Fact("nextBooking", new { bookingId = next.Id, space = next.ResourceName, starts = LookText.Utc(next.StartAtUtc), people = next.PartySize, state = LookText.Words(next.Status) });
        foreach (var b in bookings)
            page.Relate(LookKinds.Booking, b.Id, LookText.Join(", ", b.ResourceName, b.MemberName) ?? "",
                LookText.Join(", ", who.Time(b.StartAtUtc), b.OfAnEvent ? $"room for {b.PartySize}" : LookText.Count(b.PartySize, "person", "people"), LookText.Words(b.Status)), b.StartAtUtc);
    }

    /// <summary>The memberships a company pays for, or the last one when none runs: their seats, who has them, and whether they renew.</summary>
    private async Task CompanyMembershipsAsync(Page page, Guid companyId, Asker who, CancellationToken ct)
    {
        if (!who.Club) return;
        var all = await _db.ClubCorporateMemberships.AsNoTracking().Where(c => c.OrganizationId == who.Org && c.CompanyId == companyId)
            .OrderByDescending(c => c.StartsAtUtc)
            .Select(c => new
            {
                c.Id, c.Name, c.Seats, c.Status, c.RenewsAtUtc, c.NotRenewing, Why = c.NotRenewing && c.NotRenewingReason != null && c.NotRenewingReason != "", c.EndedAtUtc, Fee = c.DuesSubscriptionId != null,
                Notes = c.Notes != null && c.Notes != "" ? "notes stand on the company's page" : null,
            }).ToListAsync(ct);
        var running = all.Where(c => c.Status == CorporateMembershipStatuses.Active).ToList();
        if (running.Count == 0)
        {
            page.Fact("clubMembership", all.Select(c => LookText.Join(", ", c.Name, c.EndedAtUtc is DateTime ended ? $"{c.Status} on {who.Day(ended)}" : c.Status, c.Notes)).FirstOrDefault());
            return;
        }
        var ids = running.Select(c => c.Id).ToList();
        var people = await _db.ClubCorporateNominees.AsNoTracking()
            .Where(n => n.OrganizationId == who.Org && ids.Contains(n.CorporateMembershipId) && n.RemovedAtUtc == null)
            .Select(n => new { n.CorporateMembershipId, n.MemberId, n.MemberName, n.AddedAtUtc }).ToListAsync(ct);
        page.Fact("clubMembership", string.Join("; ", running.Select(c => LookText.Join(", ",
            c.Name, c.Status, $"{people.Count(p => p.CorporateMembershipId == c.Id)} of {c.Seats} seats taken", $"renews: {RenewalMarks.Renews(c.RenewsAtUtc, !c.NotRenewing, who.Zone)}",
            c.Why ? "why stands on the company's page" : null, c.Notes, c.Fee ? "the fee stands on the company's page" : "no fee is entered"))));
        foreach (var p in people) page.Relate(LookKinds.Member, p.MemberId, p.MemberName, "member through the company", p.AddedAtUtc);
    }
}
