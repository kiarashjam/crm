using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.Infrastructure.Services.Assistant;

/// <remarks>
/// A won or lost deal is told of whose deal it is, as every list and report counts it, whoever closed it. Everything else
/// is told of who did it.
/// </remarks>
public sealed partial class AssistantFigures
{
    private const int Newest = 10, NamesOfEach = 5;
    private const int FirstLetters = 100;

    public async Task<Result<ColleagueLook>> ColleagueAsync(Guid organizationId, Guid userId, ColleagueQuestion question, CancellationToken ct = default)
    {
        var team = await _db.OrganizationMembers.Where(m => m.OrganizationId == organizationId).Select(m => new { m.UserId, m.User.Name }).ToListAsync(ct);
        var asked = question.Who is null or "me" ? userId : Guid.TryParse(question.Who, out var id) ? id : Guid.Empty;
        if (team.FirstOrDefault(m => m.UserId == asked) is not { UserId: var who, Name: var name }) return DomainErrors.AssistantLook.UnknownChoice("colleague", question.Who ?? "", team.Select(m => m.Name).Order());
        if (question.From == null) return DomainErrors.AssistantLook.Invalid("Say \"from\" which day on.");
        var org = await _db.Organizations.Where(o => o.Id == organizationId).Select(o => new { o.Currency, o.TimeZone, o.SalesModuleOff }).FirstAsync(ct);
        if (LookInput.Period(question.From, question.To, RegionalSettings.ZoneOf(org.TimeZone), out var start, out var until) is { } wrong) return wrong;
        var end = until ?? DateTime.MaxValue;

        var did = new List<ColleagueDid>();
        void Add(string what, IEnumerable<ColleagueDidRow> rows, Dictionary<string, decimal>? sum = null, Func<Guid, string>? into = null)
        {
            var all = rows.OrderByDescending(r => r.When).ThenBy(r => r.Id).ToList();
            if (all.Count > 0) did.Add(new ColleagueDid(what, all.Count, sum, all.Take(Newest).ToList(), into == null ? null
                : all.GroupBy(r => into(r.Id)).Select(to => new ColleagueMoves(to.Key, to.Count(), to.Take(NamesOfEach).Select(r => r.Title).ToList())).OrderByDescending(to => to.Count).ThenBy(to => to.Key, StringComparer.Ordinal).ToList()));
        }

        if (!org.SalesModuleOff)
        {
            var deals = await _db.Deals.VisibleTo(_db, userId, organizationId)
                .Where(d => d.UserId == who || d.AssigneeId == who || _db.DealStageChanges.Any(c => c.DealId == d.Id && c.ChangedByUserId == who && c.ChangedAtUtc >= start && c.ChangedAtUtc < end))
                .Select(d => new { d.Id, d.Name, d.Amount, d.Currency, d.IsWon, d.ClosedAtUtc, d.CreatedAtUtc, Maker = d.UserId, Owner = d.AssigneeId ?? d.UserId }).ToListAsync(ct);
            string CurrencyOf(string? said) => RegionalSettings.TryCurrency(said, out var code) ? code : org.Currency;
            void AddDeals(string what, Func<Guid, DateTime?> when, Func<Guid, string?>? how = null, Func<Guid, string>? into = null)
            {
                var them = deals.Select(d => (Deal: d, When: when(d.Id))).Where(d => d.When != null).ToList();
                Add(what, them.Select(d => new ColleagueDidRow(LookText.Utc(d.When!.Value), LookKinds.Deal, d.Deal.Id, d.Deal.Name,
                    LookText.Join(", ", how?.Invoke(d.Deal.Id), LookText.Money(d.Deal.Amount, CurrencyOf(d.Deal.Currency))))), SumsOf(them.Select(d => (d.Deal.Amount, (string?)CurrencyOf(d.Deal.Currency)))), into);
            }

            var closed = deals.Where(d => d.Owner == who && d.IsWon != null && d.ClosedAtUtc >= start && d.ClosedAtUtc < end).ToDictionary(d => d.Id);
            var ids = deals.Select(d => d.Id).ToList();
            var moves = (await _db.DealStageChanges.Where(c => c.ChangedByUserId == who && c.ChangedAtUtc >= start && c.ChangedAtUtc < end && c.FromStageName != null && ids.Contains(c.DealId))
                .OrderBy(c => c.ChangedAtUtc).Select(c => new { c.DealId, c.FromStageName, c.ToStageName, c.ChangedAtUtc }).ToListAsync(ct)).Where(c => !closed.ContainsKey(c.DealId)).ToLookup(c => c.DealId);
            AddDeals("deals_won", id => closed.TryGetValue(id, out var d) && d.IsWon == true ? d.ClosedAtUtc : null);
            AddDeals("deals_lost", id => closed.TryGetValue(id, out var d) && d.IsWon == false ? d.ClosedAtUtc : null);
            string Into(Guid id) => moves[id].Last().ToStageName ?? "no stage";
            AddDeals("deals_moved", id => moves[id].LastOrDefault()?.ChangedAtUtc, id => $"from {moves[id].First().FromStageName} to {Into(id)}", Into);
            var opened = deals.Where(d => d.Maker == who && d.CreatedAtUtc >= start && d.CreatedAtUtc < end).ToDictionary(d => d.Id, d => (DateTime?)d.CreatedAtUtc);
            AddDeals("deals_opened", opened.GetValueOrDefault);

            var leads = _db.Leads.Where(l => l.OrganizationId == organizationId);
            Add("leads_added", (await (
                from a in _db.AuditEvents
                join l in leads on a.EntityId equals (Guid?)l.Id
                where a.OrganizationId == organizationId && a.EntityType == LookKinds.Lead && a.Action == "created" && a.ActorUserId == who && a.CreatedAtUtc >= start && a.CreatedAtUtc < end
                select new { l.Id, l.Name, l.Source, a.CreatedAtUtc }).ToListAsync(ct)).Select(l => new ColleagueDidRow(LookText.Utc(l.CreatedAtUtc), LookKinds.Lead, l.Id, l.Name, l.Source)));
            var steps = (await (
                from e in _db.LeadStatusEvents
                join l in leads on e.LeadId equals l.Id
                where e.OrganizationId == organizationId && e.ChangedByUserId == who && e.FromStatus != null && e.ChangedAtUtc >= start && e.ChangedAtUtc < end
                orderby e.ChangedAtUtc
                select new { l.Id, l.Name, e.FromStatus, e.ToStatus, e.ChangedAtUtc }).ToListAsync(ct))
                .GroupBy(e => e.Id).Select(g => (g.Last().ToStatus, Lost: LeadStatusVocabulary.IsLost(g.Last().ToStatus), Row: new ColleagueDidRow(
                    LookText.Utc(g.Last().ChangedAtUtc), LookKinds.Lead, g.Key, g.Last().Name, $"from {g.First().FromStatus} to {g.Last().ToStatus}"))).ToList();
            var statuses = steps.ToDictionary(s => s.Row.Id, s => s.ToStatus);
            Add("leads_moved", steps.Where(s => !s.Lost).Select(s => s.Row), into: id => statuses[id]);
            Add("leads_lost", steps.Where(s => s.Lost).Select(s => s.Row));
        }

        // A customer's answer is kept under the name of the colleague it went to, who did not write it.
        var entries = LastTalks.WrittenDown(_db, userId, organizationId).Where(a => a.UserId == who && a.OccurredAtUtc >= start && a.OccurredAtUtc < end && (a.Type != "email" || a.Direction != ActivityFacts.Inbound));
        foreach (var (what, kind) in new[] { ("calls", LookKinds.Call), ("meetings", LookKinds.Meeting), ("emails", LookKinds.Email), ("notes", LookKinds.Note) })
        {
            var types = ActivityService.ValidActivityTypes.Where(t => LookKinds.OfActivity(t) == kind).ToList();
            var those = entries.Where(a => types.Contains(a.Type));
            var count = await those.CountAsync(ct);
            if (count == 0) continue;
            did.Add(new ColleagueDid(what, count, null, (await those.ReadAsync(_db, organizationId, 0, Newest, !org.SalesModuleOff, null, ct))
                .Select(e => new ColleagueDidRow(e.When, kind, e.Id!.Value, LookText.Join(", ", (e.On ?? []).Select(o => o.Name).Distinct().ToArray()) ?? LookText.Words(kind)!, LookText.Clip(e.Text, FirstLetters))).ToList()));
        }

        Add("tasks_finished", (await _db.TaskItems.VisibleTo(_db, userId, organizationId).Where(WorkScope.TaskOf(who))
            .Where(t => t.Status == TaskStatus.Completed && t.CompletedAtUtc >= start && t.CompletedAtUtc < end).Select(t => new { t.Id, t.Title, t.CompletedAtUtc }).ToListAsync(ct))
            .Select(t => new ColleagueDidRow(LookText.Utc(t.CompletedAtUtc!.Value), LookKinds.Task, t.Id, t.Title, null)));
        return new ColleagueLook(new LookNameDto(LookKinds.Colleague, who, name), start, until, did);
    }
}
