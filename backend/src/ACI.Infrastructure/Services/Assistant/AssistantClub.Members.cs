using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Services.Retention;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantClub
{
    // ── members ──────────────────────────────────────────────────────────────

    private async Task<Result<object>> AtRiskAsync(Guid organizationId, Guid userId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (!await MayAsync(organizationId, userId, MemberPermissions.ClubMembers, ct))
            return DomainErrors.Permission.Missing(MemberPermissions.ClubMembers, "see which members are at risk");
        if (LookInput.Choice("level", question.State, [RiskLevels.AtRisk, RiskLevels.Watch], out var level) is { } unknown) return unknown;
        var page = Page(question, await _retention.AtRiskAsync(organizationId, level, ct));
        var ids = page.Items.Select(m => m.MemberId).ToList();
        var seen = await Members(organizationId).Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        var came = await CameToo.SinceAsync(_db, organizationId, seen.ToDictionary(m => m.Key, m => m.Value.LastVisit), zone, ct);
        var renewing = await RenewingAsync(ids, ct);
        return new LookPage<ClubAtRiskLook>(page.Total, page.Page, page.Items.Where(m => seen.ContainsKey(m.MemberId)).Select(m => new ClubAtRiskLook(
            m.MemberId, m.Name, LookInput.Plain(m.Level), m.Tier, seen[m.MemberId].LastVisit, came.GetValueOrDefault(m.MemberId)?.ToString(),
            RenewalMarks.Renews(seen[m.MemberId].RenewsAtUtc, renewing.Contains(m.MemberId), zone))).ToList());
    }

    /// <summary>
    /// Active members who made no visit since a day, a month ago when nobody says, those whose membership ends soonest first.
    /// Left out is who joined or starts later. A visit is a check-in at one of the club's venues, as in the filter "not visited"
    /// of an audience. Who came to an event or a booking since then was here all the same: that is said beside it, and counted.
    /// </summary>
    private async Task<Result<object>> NotSeenAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var since = RegionalSettings.StartOfDayUtc(RegionalSettings.TodayIn(zone, now).AddMonths(-1), zone);
        if (question.Since != null && LookInput.Moment("since", question.Since, zone, out since) is { } wrong) return wrong;
        if (since > now) return DomainErrors.AssistantLook.Invalid("\"since\" is a day that is over: who has not been here since then?");
        var missing = Members(organizationId).Where(m => m.Status == "Active" && m.JoinedAtUtc < since && (m.StartsOnUtc == null || m.StartsOnUtc < since) && (m.LastVisit == null || m.LastVisit < since));
        var (skip, take, page) = LookInput.Paging(question.Take, question.Page);
        var items = await missing.OrderBy(m => m.RenewsAtUtc).ThenBy(m => m.LastName).ThenBy(m => m.FirstName).ThenBy(m => m.Id).Skip(skip).Take(take).ToListAsync(ct);
        var came = await CameToo.SinceAsync(_db, organizationId, items.ToDictionary(m => m.Id, m => m.LastVisit), zone, ct);
        var renewing = await RenewingAsync(items.Select(m => m.Id).ToList(), ct);
        var total = await missing.CountAsync(ct);
        var here = await missing.CountAsync(m =>
            _db.ClubReservations.Any(b => b.OrganizationId == organizationId && b.MemberId == m.Id && CameToo.Kept.Contains(b.Status) && b.StartAtUtc >= since && b.StartAtUtc <= now)
            || _db.ClubEventRegistrations.Any(r => r.OrganizationId == organizationId && r.MemberId == m.Id && r.Status == RegistrationStatuses.CheckedIn && _db.ClubEvents.Any(e => e.Id == r.EventId && e.StartAtUtc >= since)), ct);
        return new LookPage<ClubNotSeenLook>(total, page, items.Select(m => new ClubNotSeenLook(
            m.Id, $"{m.FirstName} {m.LastName}".Trim(), m.Tier, RegionalSettings.TodayIn(zone, m.JoinedAtUtc), m.LastVisit, came.GetValueOrDefault(m.Id)?.ToString(),
            RenewalMarks.Renews(m.RenewsAtUtc, renewing.Contains(m.Id), zone))).ToList())
        {
            Groups = new[] { new LookGroup("No event and no booking either", total - here), new LookGroup("Came to an event or a booking", here) }.Where(g => g.Count > 0).ToList(),
            From = since,
        };
    }

    /// <summary>Those of them whose membership nobody marked as not renewing.</summary>
    private async Task<HashSet<Guid>> RenewingAsync(List<Guid> members, CancellationToken ct) =>
        (await _db.ClubMembers.AsNoTracking().Where(m => members.Contains(m.Id)).NotMarkedNotRenewing(_db).Select(m => m.Id).ToListAsync(ct)).ToHashSet();

    private sealed class Seen
    {
        public Guid Id { get; init; }
        public string FirstName { get; init; } = "";
        public string LastName { get; init; } = "";
        public string Tier { get; init; } = "";
        public string Status { get; init; } = "";
        public DateTime JoinedAtUtc { get; init; }
        public DateTime? StartsOnUtc { get; init; }
        public DateTime RenewsAtUtc { get; init; }
        public DateTime? LastVisit { get; init; }
    }

    /// <summary>The members, each with when they were last here.</summary>
    private IQueryable<Seen> Members(Guid organizationId) =>
        _db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId && m.ErasedAtUtc == null).Select(m => new Seen
        {
            Id = m.Id, FirstName = m.FirstName, LastName = m.LastName, Tier = m.Tier, Status = m.Status, JoinedAtUtc = m.JoinedAtUtc, StartsOnUtc = m.StartsOnUtc, RenewsAtUtc = m.RenewsAtUtc,
            LastVisit = _db.ClubVisits.Where(v => v.OrganizationId == organizationId && v.MemberId == m.Id).Max(v => (DateTime?)v.VisitedAtUtc),
        });

    /// <summary>Whose joining day comes round: in the next fortnight when nobody says, as on Today at the Club.</summary>
    private async Task<Result<object>> AnniversariesAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to) is { } wrong) return wrong;
        var first = RegionalSettings.TodayIn(zone, from);
        var last = to is DateTime end ? RegionalSettings.TodayIn(zone, end.AddTicks(-1)) : first.AddDays(13);
        if (last > first.AddYears(1)) return DomainErrors.AssistantLook.Invalid("Ask for at most a year at a time.");
        var found = await _reports.AnniversariesAsync(organizationId, first, last, zone, ct);
        return Page(question, found.Select(a => new ClubAnniversaryLook(a.MemberId, $"{a.FirstName} {a.LastName}".Trim(), a.Tier, DateOnly.ParseExact(a.Date, "yyyy-MM-dd"), a.Years)).ToList())
            with { From = RegionalSettings.StartOfDayUtc(first, zone), To = RegionalSettings.StartOfDayUtc(last.AddDays(1), zone) };
    }

    /// <summary>"To decide" is no state of its own: it is every application that waits for somebody of the team.</summary>
    private const string ToDecide = "ToDecide";

    private async Task<Result<object>> ApplicationsAsync(Guid organizationId, Guid userId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of an application", question.State, [ToDecide, .. ApplicationStatuses.All], out var state) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to, otherwise: DateTime.MinValue) is { } wrong) return wrong;
        var all = (await _applications.ListAsync(organizationId, ct)).Where(a => a.SubmittedAtUtc >= from && (to == null || a.SubmittedAtUtc < to)).ToList();
        var waiting = all.Where(a => ApplicationStatuses.ToDecide.Contains(a.Status)).OrderBy(a => a.SubmittedAtUtc).ToList();
        // Who has waited longest comes first; those that were decided on follow, the newest first as on their page.
        var asked = state == ToDecide ? waiting : waiting.Concat(all.Except(waiting)).Where(a => state == null || a.Status == state);
        var page = Page(question, asked.Select(a => new ClubApplicationLook(
            a.Id, $"{a.FirstName} {a.LastName}".Trim(), a.RequestedTier, LookInput.Plain(a.Status), a.SubmittedAtUtc,
            ApplicationStatuses.ToDecide.Contains(a.Status) ? null : a.ApprovedAtUtc ?? a.ReviewedAtUtc,
            ApplicationStatuses.ToDecide.Contains(a.Status) ? LookText.DaysSince(a.SubmittedAtUtc, zone) : null,
            a.ProposerName, a.SeconderName, a.ReferredByMemberName ?? a.ReferredByName, a.LeadId, a.ContactId, a.MemberId, a.Source == ApplicationSources.PublicForm)).ToList(), a => a.State);
        return new ClubApplicationPage(page.Total, page.Page, page.Items, waiting.Count, await MayAsync(organizationId, userId, MemberPermissions.ClubMembers, ct)) { Groups = page.Groups };
    }

    private async Task<Result<object>> VisitsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        // "When was she last here?" has no first day; "who is here?" is about today.
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to, otherwise: question.Member == null ? null : DateTime.MinValue) is { } wrong) return wrong;
        if (question.Member is Guid asked && await _club.MemberRefAsync(organizationId, asked, ct) == null) return DomainErrors.Club.MemberNotFound;
        // Whoever asks when somebody was last here would take the last visit for it.
        var came = question.Member is not Guid member ? null : (await CameToo.SinceAsync(_db, organizationId, new Dictionary<Guid, DateTime?>
        {
            [member] = await _db.ClubVisits.Where(v => v.OrganizationId == organizationId && v.MemberId == member).MaxAsync(v => (DateTime?)v.VisitedAtUtc, ct),
        }, zone, ct)).GetValueOrDefault(member)?.ToString() ?? "no event and no booking";
        var visits = _db.ClubVisits.Where(v => v.OrganizationId == organizationId && v.VisitedAtUtc >= from
            && (to == null || v.VisitedAtUtc < to) && (question.Member == null || v.MemberId == question.Member));
        var venues = await visits.GroupBy(v => v.Venue).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var (skip, take, page) = LookInput.Paging(question.Take, question.Page);
        var items = await visits.OrderByDescending(v => v.VisitedAtUtc).ThenBy(v => v.Id).Skip(skip).Take(take)
            .Select(v => new ClubVisitLook(v.MemberId, v.MemberName, v.MemberTier, v.Venue, v.VisitedAtUtc, v.GuestCount)).ToListAsync(ct);
        return new ClubVisitPage(venues.Sum(v => v.Count), page, items, came)
        {
            Groups = venues.OrderByDescending(v => v.Count).ThenBy(v => v.Key).Take(LookInput.MostGroups).Select(v => new LookGroup(v.Key, v.Count)).ToList(),
            MoreGroups = venues.Count > LookInput.MostGroups ? venues.Count - LookInput.MostGroups : null,
            From = from == DateTime.MinValue ? null : from, To = to,
        };
    }

    private async Task<Result<object>> CirclesAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        var all = (await _circles.ListAsync(organizationId, null, ct)).Value;
        if (!all.FieldFound) return DomainErrors.AssistantLook.Invalid("This club has no circles: its members have no field for their interests.");
        if (question.Circle == null) return Page(question, all.Circles);
        var circle = all.Circles.FirstOrDefault(c => LookInput.Same(c.Name, question.Circle));
        if (circle == null) return DomainErrors.AssistantLook.UnknownChoice("circle", question.Circle, all.Circles.Select(c => c.Name));
        var members = Page(question, (await _circles.DetailAsync(organizationId, null, circle.Name, ct)).Value.Members);
        var came = await CameToo.SinceAsync(_db, organizationId, members.Items.ToDictionary(m => m.Id, m => m.LastVisitAtUtc), zone, ct);
        return new LookPage<ClubCircleMemberLook>(members.Total, members.Page, members.Items.Select(m => new ClubCircleMemberLook(m.Id, m.Name, m.Tier, m.LastVisitAtUtc, came.GetValueOrDefault(m.Id)?.ToString())).ToList());
    }

    // ── companies and private events ─────────────────────────────────────────

    private async Task<Result<object>> CompanyMembershipsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of a company membership", question.State, CorporateMembershipStatuses.All, out var state) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to, otherwise: DateTime.MinValue) is { } wrong) return wrong;
        // One that was ended by hand keeps the day on which it would have renewed.
        var rows = await _db.ClubCorporateMemberships.AsNoTracking()
            .Where(m => m.OrganizationId == organizationId && (m.EndedAtUtc ?? m.RenewsAtUtc) >= from && (to == null || (m.EndedAtUtc ?? m.RenewsAtUtc) < to) && (state == null || m.Status == state))
            .OrderBy(m => m.EndedAtUtc ?? m.RenewsAtUtc).ThenBy(m => m.Id).ToListAsync(ct);
        var seated = (await _db.ClubCorporateNominees.AsNoTracking().Where(n => n.OrganizationId == organizationId && n.RemovedAtUtc == null)
            .OrderBy(n => n.MemberName).ThenBy(n => n.MemberId).ToListAsync(ct)).ToLookup(n => n.CorporateMembershipId, n => new ClubSeatLook(n.MemberId, n.MemberName));
        return Page(question, rows.Select(m => new ClubCompanyMembershipLook(
            m.Id, m.CompanyId, m.CompanyName, m.Name, m.Status, m.Seats, seated[m.Id].Count(), seated[m.Id].ToList(),
            RegionalSettings.TodayIn(zone, m.StartsAtUtc), RegionalSettings.TodayIn(zone, m.EndedAtUtc ?? m.RenewsAtUtc), !m.NotRenewing && m.Status == CorporateMembershipStatuses.Active,
            m.DuesSubscriptionId != null, m.NotRenewing && !string.IsNullOrWhiteSpace(m.NotRenewingReason), !string.IsNullOrWhiteSpace(m.Notes))).ToList(), m => m.State);
    }

    private async Task<Result<object>> PrivateEventsAsync(Guid organizationId, Guid userId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of a private event", question.State, PrivateEventStatuses.All, out var state) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to) is { } wrong) return wrong;
        var asked = _db.ClubPrivateEvents.Where(e => e.OrganizationId == organizationId && e.EndAtUtc > from && (to == null || e.StartAtUtc < to) && (state == null || e.Status == state));
        var events = await asked.OrderBy(e => e.StartAtUtc).ThenBy(e => e.Id)
            .Select(e => new
            {
                e.Id, e.Title, e.Status, e.StartAtUtc, e.EndAtUtc, e.CompanyId, e.ContactId, e.GuestCount, Deposit = e.DepositChargeId != null, Remark = e.Notes != null && e.Notes != "",
                Menu = _db.ClubPrivateEventLines.Any(l => l.PrivateEventId == e.Id),
                Company = _db.Companies.Where(c => c.Id == e.CompanyId).Select(c => c.Name).FirstOrDefault(),
                Contact = _db.Contacts.Where(c => c.Id == e.ContactId).Select(c => c.Name).FirstOrDefault(),
                Named = _db.ClubPrivateEventGuests.Count(g => g.PrivateEventId == e.Id),
                Arrived = _db.ClubPrivateEventGuests.Count(g => g.PrivateEventId == e.Id && g.CheckedInAtUtc != null),
            }).ToListAsync(ct);
        // Not the room it was moved out of, whose hold is kept as cancelled.
        var spaces = (await _db.ClubReservations.Where(b => b.OrganizationId == organizationId && b.Status != ReservationStatuses.Cancelled && asked.Any(e => e.Id == b.PrivateEventId))
            .Select(b => new { b.PrivateEventId, b.ResourceName, Holds = _db.ClubResources.Where(s => s.Id == b.ResourceId).Select(s => s.Capacity).FirstOrDefault() }).Distinct().ToListAsync(ct))
            .ToLookup(b => b.PrivateEventId!.Value);
        var page = Page(question, events.Select(e => new ClubPrivateEventLook(
            e.Id, e.Title, e.Status, e.StartAtUtc, e.EndAtUtc, e.Company ?? e.Contact, e.CompanyId, e.ContactId, e.GuestCount,
            spaces[e.Id].Select(s => s.ResourceName).Order(StringComparer.Ordinal).ToList(), e.Named, e.Arrived,
            spaces[e.Id].Any() ? spaces[e.Id].Sum(s => s.Holds) : null, spaces[e.Id].Max(s => (int?)s.Holds), e.Menu, e.Deposit, e.Remark)).ToList(), e => e.State);
        return new ClubPrivateEventPage(page.Total, page.Page, page.Items, await MayAsync(organizationId, userId, MemberPermissions.ClubMembers, ct)) { Groups = page.Groups, From = from, To = to };
    }

    // ── the club in numbers ──────────────────────────────────────────────────

    private async Task<Result<object>> CountsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var today = RegionalSettings.TodayIn(zone, now);
        var yearAgo = RegionalSettings.StartOfDayUtc(new DateOnly(today.Year, today.Month, 1).AddMonths(-11), zone);
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to, otherwise: yearAgo) is { } wrong) return wrong;
        var report = await _reports.ReportAsync(organizationId, new ClubReportQuery(from, to ?? now, "month"), ct);
        if (!report.IsSuccess) return report.Error;
        var (periods, members) = (report.Value.Periods, report.Value.Members);

        var states = await _db.ClubMembers.Where(m => m.OrganizationId == organizationId).GroupBy(m => m.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        // When somebody left is kept only where billing lapsed them; otherwise it is the last time their state was changed.
        var left = await _db.ClubMembers.Where(m => m.OrganizationId == organizationId && ClubRenewalService.LeftStatuses.Contains(m.Status))
            .Select(m => new
            {
                Joined = m.JoinedAtUtc,
                At = m.BillingLapsedAtUtc ?? _db.AuditEvents.Where(a => a.OrganizationId == organizationId && a.EntityType == "member" && a.EntityId == m.Id && a.Action == "updated" && a.Summary.Contains("status"))
                    .Max(a => (DateTime?)a.CreatedAtUtc),
            }).ToListAsync(ct);
        var here = await _db.ClubMembers.Where(m => m.OrganizationId == organizationId && !ClubRenewalService.LeftStatuses.Contains(m.Status))
            .Select(m => new { Joined = m.JoinedAtUtc, m.StartsOnUtc, m.StartUndetermined, Pending = m.Status == "Pending" }).ToListAsync(ct);
        var begun = here.ToLookup(m => !m.Pending && m.Joined < now);
        ClubMembersOn On(DateTime at) => new(RegionalSettings.TodayIn(zone, at), begun[true].Count(m => m.Joined < at) + left.Count(m => m.Joined < at && m.At >= at),
            at < now ? left.Count(m => m.Joined < at && m.At == null) : 0);
        return new ClubCountsLook(
            from, to ?? now, On(from), On(to < now ? to.Value.AddTicks(-1) : now),
            begun[false].GroupBy(m => m.StartUndetermined ? "not decided" : LookText.Day(m.StartsOnUtc ?? m.Joined, zone)).Select(g => new LookGroup(g.Key, g.Count())).OrderBy(g => g.Key, StringComparer.Ordinal).ToList(),
            states.Select(s => new LookGroup(LookInput.Plain(s.Key), s.Count)).OrderByDescending(g => g.Count).ThenBy(g => g.Key).ToList(),
            members.ActiveByTier.Select(t => new LookGroup(t.Name, t.Count)).ToList(),
            periods.Select((p, i) => new ClubMonthLook(p.Start[..7], members.JoinedByPeriod[i], left.Count(m => m.At >= p.StartUtc && m.At < p.EndUtc))).ToList(),
            left.Count(m => m.At == null), report.Value.Events, report.Value.Visits);
    }
}
