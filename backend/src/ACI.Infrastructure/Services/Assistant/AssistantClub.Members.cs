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

    private async Task<Result<object>> AtRiskAsync(Guid organizationId, Guid userId, ClubQuestion question, CancellationToken ct)
    {
        if (!(await _permissions.PermissionsAsync(userId, organizationId, ct)).Contains(MemberPermissions.ClubMembers))
            return DomainErrors.Permission.Missing(MemberPermissions.ClubMembers, "see which members are at risk");
        if (LookInput.Choice("level", question.State, [RiskLevels.AtRisk, RiskLevels.Watch], out var level) is { } unknown) return unknown;
        return Page(question, (await _retention.AtRiskAsync(organizationId, level, ct)).Select(m => new ClubAtRiskLook(m.MemberId, m.Name, LookInput.Plain(m.Level))).ToList());
    }

    private async Task<Result<object>> ApplicationsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of an application", question.State, ApplicationStatuses.All, out var state) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to, otherwise: DateTime.MinValue) is { } wrong) return wrong;
        return Page(question, (await _applications.ListAsync(organizationId, ct))
            .Where(a => a.SubmittedAtUtc >= from && (to == null || a.SubmittedAtUtc < to) && (state == null || a.Status == state))
            .Select(a => new ClubApplicationLook(
                a.Id, $"{a.FirstName} {a.LastName}".Trim(), a.RequestedTier, LookInput.Plain(a.Status), a.SubmittedAtUtc, a.ApprovedAtUtc ?? a.ReviewedAtUtc,
                a.ProposerName, a.SeconderName, a.ReferredByMemberName ?? a.ReferredByName, a.LeadId, a.ContactId, a.MemberId, a.Source == ApplicationSources.PublicForm)).ToList(), a => a.State);
    }

    private async Task<Result<object>> VisitsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        // "When was she last here?" has no first day; "who is here?" is about today.
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to, otherwise: question.Member == null ? null : DateTime.MinValue) is { } wrong) return wrong;
        if (question.Member is Guid asked && await _club.MemberRefAsync(organizationId, asked, ct) == null) return DomainErrors.Club.MemberNotFound;
        var visits = _db.ClubVisits.Where(v => v.OrganizationId == organizationId && v.VisitedAtUtc >= from
            && (to == null || v.VisitedAtUtc < to) && (question.Member == null || v.MemberId == question.Member));
        var venues = await visits.GroupBy(v => v.Venue).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);
        var (skip, take, page) = LookInput.Paging(question.Take, question.Page);
        var items = await visits.OrderByDescending(v => v.VisitedAtUtc).ThenBy(v => v.Id).Skip(skip).Take(take)
            .Select(v => new ClubVisitLook(v.MemberId, v.MemberName, v.MemberTier, v.Venue, v.VisitedAtUtc, v.GuestCount)).ToListAsync(ct);
        return new LookPage<ClubVisitLook>(venues.Sum(v => v.Count), page, items)
        {
            Groups = venues.OrderByDescending(v => v.Count).ThenBy(v => v.Key).Take(LookInput.MostGroups).Select(v => new LookGroup(v.Key, v.Count)).ToList(),
            MoreGroups = venues.Count > LookInput.MostGroups ? venues.Count - LookInput.MostGroups : null,
            From = from == DateTime.MinValue ? null : from, To = to,
        };
    }

    private async Task<Result<object>> CirclesAsync(Guid organizationId, ClubQuestion question, CancellationToken ct)
    {
        var all = (await _circles.ListAsync(organizationId, null, ct)).Value;
        if (!all.FieldFound) return DomainErrors.AssistantLook.Invalid("This club has no circles: its members have no field for their interests.");
        if (question.Circle == null) return Page(question, all.Circles);
        var circle = all.Circles.FirstOrDefault(c => LookInput.Same(c.Name, question.Circle));
        if (circle == null) return DomainErrors.AssistantLook.UnknownChoice("circle", question.Circle, all.Circles.Select(c => c.Name));
        return Page(question, (await _circles.DetailAsync(organizationId, null, circle.Name, ct)).Value.Members.Select(m => new ClubCircleMemberLook(m.Id, m.Name, m.Tier, m.LastVisitAtUtc)).ToList());
    }

    // ── companies and private events ─────────────────────────────────────────

    private async Task<Result<object>> CompanyMembershipsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of a company membership", question.State, CorporateMembershipStatuses.All, out var state) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to, otherwise: DateTime.MinValue) is { } wrong) return wrong;
        var rows = await _db.ClubCorporateMemberships.AsNoTracking()
            .Where(m => m.OrganizationId == organizationId && m.RenewsAtUtc >= from && (to == null || m.RenewsAtUtc < to) && (state == null || m.Status == state))
            .OrderBy(m => m.RenewsAtUtc).ThenBy(m => m.Id).ToListAsync(ct);
        var seated = (await _db.ClubCorporateNominees.AsNoTracking().Where(n => n.OrganizationId == organizationId && n.RemovedAtUtc == null)
            .OrderBy(n => n.MemberName).ThenBy(n => n.MemberId).ToListAsync(ct)).ToLookup(n => n.CorporateMembershipId, n => new ClubSeatLook(n.MemberId, n.MemberName));
        return Page(question, rows.Select(m => new ClubCompanyMembershipLook(
            m.Id, m.CompanyId, m.CompanyName, m.Name, m.Status, m.Seats, seated[m.Id].Count(), seated[m.Id].ToList(),
            RegionalSettings.TodayIn(zone, m.StartsAtUtc), RegionalSettings.TodayIn(zone, m.RenewsAtUtc), !m.NotRenewing && m.Status == CorporateMembershipStatuses.Active)).ToList(), m => m.State);
    }

    private async Task<Result<object>> PrivateEventsAsync(Guid organizationId, ClubQuestion question, TimeZoneInfo zone, CancellationToken ct)
    {
        if (LookInput.Choice("state of a private event", question.State, PrivateEventStatuses.All, out var state) is { } unknown) return unknown;
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to) is { } wrong) return wrong;
        var asked = _db.ClubPrivateEvents.Where(e => e.OrganizationId == organizationId && e.EndAtUtc > from && (to == null || e.StartAtUtc < to) && (state == null || e.Status == state));
        var events = await asked.OrderBy(e => e.StartAtUtc).ThenBy(e => e.Id)
            .Select(e => new
            {
                e.Id, e.Title, e.Status, e.StartAtUtc, e.EndAtUtc, e.CompanyId, e.ContactId, e.GuestCount,
                Company = _db.Companies.Where(c => c.Id == e.CompanyId).Select(c => c.Name).FirstOrDefault(),
                Contact = _db.Contacts.Where(c => c.Id == e.ContactId).Select(c => c.Name).FirstOrDefault(),
                Named = _db.ClubPrivateEventGuests.Count(g => g.PrivateEventId == e.Id),
                Arrived = _db.ClubPrivateEventGuests.Count(g => g.PrivateEventId == e.Id && g.CheckedInAtUtc != null),
            }).ToListAsync(ct);
        var spaces = (await _db.ClubReservations.Where(b => b.OrganizationId == organizationId && asked.Any(e => e.Id == b.PrivateEventId))
            .Select(b => new { b.PrivateEventId, b.ResourceName }).ToListAsync(ct)).ToLookup(b => b.PrivateEventId!.Value, b => b.ResourceName);
        return Page(question, events.Select(e => new ClubPrivateEventLook(
            e.Id, e.Title, e.Status, e.StartAtUtc, e.EndAtUtc, e.Company ?? e.Contact, e.CompanyId, e.ContactId, e.GuestCount,
            spaces[e.Id].Distinct().Order(StringComparer.Ordinal).ToList(), e.Named, e.Arrived)).ToList(), e => e.State) with { From = from, To = to };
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
            .Select(m => m.BillingLapsedAtUtc ?? _db.AuditEvents.Where(a => a.OrganizationId == organizationId && a.EntityType == "member" && a.EntityId == m.Id && a.Action == "updated" && a.Summary.Contains("status"))
                .Max(a => (DateTime?)a.CreatedAtUtc)).ToListAsync(ct);
        return new ClubCountsLook(
            from, to ?? now,
            states.Select(s => new LookGroup(LookInput.Plain(s.Key), s.Count)).OrderByDescending(g => g.Count).ThenBy(g => g.Key).ToList(),
            members.ActiveByTier.Select(t => new LookGroup(t.Name, t.Count)).ToList(),
            periods.Select((p, i) => new ClubMonthLook(p.Start[..7], members.JoinedByPeriod[i], left.Count(l => l >= p.StartUtc && l < p.EndUtc))).ToList(),
            left.Count(l => l == null), report.Value.Events, report.Value.Visits);
    }
}
