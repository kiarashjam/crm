using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantWorkReads
{
    private const string NoSource = "No source", NoTown = "No town", NoTag = "No tag", NoStep = "No step";

    private sealed class LeadFacts
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public string? Company { get; init; }
        public string? Town { get; set; }
        public string? ContactPerson { get; init; }
        public string? Email { get; init; }
        public string? Phone { get; init; }
        public string Status { get; init; } = "";
        public string? Source { get; set; }
        public Guid? OwnerId { get; init; }
        public string? Owner { get; init; }
        public int? Score { get; init; }
        public bool IsConverted { get; init; }
        public bool Waits { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public DateTime? LastContactedAt { get; init; }
        public string? PipelineState { get; init; }
        public Guid? DealId { get; init; }

        public string State { get; set; } = "";
        public string? Step { get; set; }
        public string? Reason { get; set; }
        public LeadNextStep.Step? Next { get; set; }

        /// <summary>Whether the tracker says that somebody tried to reach them, whatever came of it.</summary>
        public bool Tried => LeadPhases.Answer(PipelineState, "outreachStatus") is { Length: > 0 };
    }

    private static readonly Expression<Func<Lead, LeadFacts>> FactsOfLead = l => new LeadFacts
    {
        Id = l.Id,
        Name = l.Name,
        Company = l.Company != null ? l.Company.Name : null,
        Town = l.City,
        ContactPerson = l.ContactPersonName,
        // A restaurant is reached through whoever runs it, as the app's own e-mails to it are.
        Email = l.ContactPersonEmail != null && l.ContactPersonEmail != "" ? l.ContactPersonEmail : l.Email,
        Phone = l.ContactPersonPhone != null && l.ContactPersonPhone != "" ? l.ContactPersonPhone : l.Phone,
        Status = l.Status,
        Source = l.Source,
        OwnerId = l.AssignedToUserId,
        Owner = l.AssignedToUser != null ? l.AssignedToUser.Name : null,
        Score = l.LeadScore,
        IsConverted = l.IsConverted,
        Waits = !l.IsConverted && l.FirstResponseAtUtc == null && l.FirstResponseDueAtUtc != null,
        CreatedAtUtc = l.CreatedAtUtc,
        LastContactedAt = l.LastContactedAt,
        PipelineState = l.PipelineState,
        DealId = l.ConvertedToDealId,
    };

    public async Task<Result<AssistantWorkList<AssistantLeadRow>>> LeadsAsync(Guid userId, Guid organizationId, AssistantLeadQuery query, CancellationToken ct = default)
    {
        var asked = new Asked(query);
        var here = await PlaceAsync(organizationId, ct);
        var all = _db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId);

        var sort = asked.Word("sort", query.Sort, "newest", "oldest", "waiting_longest", "score", "name", "last_contact") ?? (query.WaitingOnly == true ? "waiting_longest" : query.QuietSince != null ? "last_contact" : "newest");
        var groupBy = asked.Word("group", query.GroupBy, "status", "source", "owner", "month", "step", "loss_reason", "town", "tag");
        var aboutReasons = query.LossReason != null || groupBy == "loss_reason";
        // One rule for a list and for its groups, so that the same question has the same number: the open ones, or all when it
        // is about who came in a period, who has a status, or these very leads. Whom to call or to answer is asked of the open
        // ones in any period. What else there is stands beside it.
        var toDo = query.WaitingOnly == true || query.NotCalled == true || query.QuietSince != null;
        var state = asked.Word("state", query.State, "open", "lost", "converted", "all")
            ?? (aboutReasons ? "lost" : query.Ids != null || (query.From ?? query.To) != null && !toDo || query.Statuses is { Count: > 0 } ? "all" : "open");
        if (aboutReasons && state != "lost") asked.Refuse(DomainErrors.AssistantDoor.Unanswerable("Only lost leads have a reason. Ask for the lost ones."));
        asked.InOrder("from", query.From, "to", query.To);
        var steps = asked.PickAll("step", query.Steps, [.. LeadTracker.Steps.Select(s => s.Name), NoStep]);

        // The workspace's own lists, and what its leads still hold from before.
        var statuses = query.Statuses is not { Count: > 0 } ? null : asked.PickAll("status", query.Statuses,
            (await _db.LeadStatuses.AsNoTracking().Where(s => s.OrganizationId == organizationId).OrderBy(s => s.DisplayOrder).Select(s => s.Name).ToListAsync(ct))
                .Union(await all.Select(l => l.Status).Distinct().ToListAsync(ct)).ToList());
        var sources = query.Sources is not { Count: > 0 } ? null : asked.PickAll("source", query.Sources,
            (await _db.LeadSources.AsNoTracking().Where(s => s.OrganizationId == organizationId).OrderBy(s => s.DisplayOrder).Select(s => s.Name).ToListAsync(ct))
                .Union(await all.Where(l => l.Source != null).Select(l => l.Source!).Distinct().ToListAsync(ct)).Append(NoSource).ToList());
        var towns = string.IsNullOrWhiteSpace(query.Town) ? null : asked.PickTyped("town", query.Town,
            [.. await all.Where(l => l.City != null && l.City != "").Select(l => l.City!).Distinct().OrderBy(c => c).ToListAsync(ct), NoTown],
            NoTown, "No lead has a town written down, so nobody can say who comes from there.");

        var leads = all;
        if (asked.Ids(query.Ids) is { } ids) leads = leads.Where(l => ids.Contains(l.Id));
        // As the Leads page's own filters: mine are those given to me.
        var owner = MatchKeys.Fold(query.Owner);
        if (owner == "me") leads = leads.Where(l => l.AssignedToUserId == userId);
        else if (owner == "nobody") leads = leads.Where(l => l.AssignedToUserId == null);
        else if (owner != "")
        {
            var colleague = await ColleagueAsync(asked, owner, organizationId, ct);
            leads = leads.Where(l => l.AssignedToUserId == colleague);
        }
        if (state == "converted") leads = leads.Where(l => l.IsConverted);
        else if (state == "lost") leads = leads.Where(l => !l.IsConverted);
        if (query.From is DateOnly from) { var start = here.Start(from); leads = leads.Where(l => l.CreatedAtUtc >= start); }
        if (query.To is DateOnly to) { var end = here.Start(to.AddDays(1)); leads = leads.Where(l => l.CreatedAtUtc < end); }
        if (query.QuietSince is DateOnly quietSince) { var start = here.Start(quietSince); leads = leads.Where(l => l.CreatedAtUtc < start && (l.LastContactedAt == null || l.LastContactedAt < start)); }
        if (query.WaitingOnly == true) leads = leads.Where(l => !l.IsConverted && l.FirstResponseAtUtc == null && l.FirstResponseDueAtUtc != null);
        if (query.NotCalled == true) leads = NotCalled(leads);

        var tags = new List<(Guid LeadId, Guid? TagId, string Name)>();
        if (!string.IsNullOrWhiteSpace(query.Tag) || groupBy == "tag")
        {
            var known = await _db.Tags.AsNoTracking().Where(t => t.OrganizationId == organizationId).OrderBy(t => t.Name).Select(t => new { t.Id, t.Name }).ToListAsync(ct);
            var wanted = asked.Pick("tag", query.Tag, known, t => t.Name, t => t.Id)?.Select(t => t.Id).ToList();
            var worn = _db.RecordTags.Where(t => t.OrganizationId == organizationId && t.EntityType == RecordTypes.Lead);
            if (wanted != null) leads = leads.Where(l => worn.Any(t => t.RecordId == l.Id && wanted.Contains(t.TagId)));
            if (groupBy == "tag")
                tags = (await worn.Select(t => new { t.RecordId, t.TagId, t.Tag.Name }).ToListAsync(ct)).Select(t => (t.RecordId, (Guid?)t.TagId, t.Name)).ToList();
        }
        if (asked.Refusal is { } refusal) return refusal;

        var fitting = (await JudgedAsync(leads, here, ct)).Where(l => (query.NotCalled != true || !l.Tried)
            && (steps?.Contains(MatchKeys.Fold(l.Step ?? NoStep)) ?? true)
            && (statuses?.Contains(MatchKeys.Fold(l.Status)) ?? true)
            && (sources?.Contains(MatchKeys.Fold(l.Source ?? NoSource)) ?? true)).ToList();
        bool InState(LeadFacts l) => state == "all" || l.State == state;
        bool InTown(LeadFacts l) => towns?.Contains(MatchKeys.Fold(l.Town ?? NoTown)) ?? true;
        bool HasWords(LeadFacts l) => asked.Words.AreIn(l.Name, l.Company, l.Town, l.ContactPerson, l.Owner);
        var found = fitting.Where(l => InState(l) && InTown(l)).ToList();
        var reasons = asked.PickTyped("reason", query.LossReason, found.Select(l => l.Reason ?? NoReason).Distinct().ToList(), NoReason, "No lead was lost here with a reason written down.");
        if (asked.Refusal is { } unknown) return unknown;
        if (reasons != null) found = found.Where(l => reasons.Contains(MatchKeys.Fold(l.Reason ?? NoReason))).ToList();
        found = found.Where(HasWords).ToList();
        var note = LookText.Join(" ", asked.Note, asked.Words.Left(found.Count));
        if (towns is { Count: 0 }) note += $" Without \"town\", {fitting.Count(l => InState(l) && HasWords(l))} fit.";

        var answer = new AssistantWorkList<AssistantLeadRow>(found.Count, asked.Page, null)
        {
            State = state, Note = note,
            OtherStates = state != "open" || towns is { Count: 0 } ? null : fitting.Where(l => !InState(l) && InTown(l) && HasWords(l)).GroupBy(l => l.State).ToDictionary(g => g.Key, g => g.Count()),
        };
        // What became of those who came can only be told where nobody is left out.
        var tell = groupBy is "source" or "owner" or "month" or "town" or "tag" && state == "all" ? await OutcomesAsync(found, userId, organizationId, here, ct) : null;
        if (groupBy == "tag")
        {
            // One lead counts at each of its tags.
            var of = tags.ToLookup(t => t.LeadId, t => (t.TagId, t.Name));
            var (groups, more) = Grouped(asked, found.SelectMany(l => of[l.Id].DefaultIfEmpty((null, NoTag)).Select(tag => (Lead: l, Tag: tag))), t => t.Tag, tell: tell == null ? null : (group, rows) => tell(group, rows.Select(r => r.Lead).ToList()));
            answer = answer with { Groups = groups, MoreGroups = more };
        }
        else if (groupBy != null)
        {
            var (groups, more) = Grouped(asked, found, l => groupBy switch
            {
                "status" => (null, l.Status),
                "source" => (null, l.Source ?? NoSource),
                "owner" => (l.OwnerId, l.Owner ?? "Nobody"),
                "step" => (null, l.Step ?? NoStep),
                "loss_reason" => (null, l.Reason ?? NoReason),
                "town" => (null, l.Town ?? NoTown),
                _ => (null, MonthOf(here.DayOf(l.CreatedAtUtc))),
            }, months: groupBy == "month", tell);
            answer = answer with { Groups = groups, MoreGroups = more, MonthOf = groupBy == "month" ? "came" : null };
        }
        if (groupBy != null && query.Take == null) return answer;

        var page = PageOf(asked, (sort switch
        {
            "oldest" => found.OrderBy(l => l.CreatedAtUtc),
            "waiting_longest" => found.OrderByDescending(l => l.Waits).ThenBy(l => l.CreatedAtUtc),
            "score" => found.OrderByDescending(l => l.Score ?? int.MinValue),
            "name" => found.OrderBy(l => MatchKeys.Fold(l.Name), StringComparer.Ordinal),
            // Those nobody has spoken to for longest first.
            "last_contact" => found.OrderBy(l => l.LastContactedAt ?? DateTime.MinValue).ThenBy(l => l.CreatedAtUtc),
            _ => found.OrderByDescending(l => l.CreatedAtUtc),
        }).ThenBy(l => l.Id));
        var stopped = await StoppedAsync(page, organizationId, ct);
        var spoken = await LastTalks.OfLeadsAsync(_db, page.Select(l => l.Id).ToList(), userId, organizationId, ct);
        return answer with
        {
            Items = page.Select(l => new AssistantLeadRow(
                l.Id, l.Name, l.Company, l.Town, l.Phone, l.Email, l.State, l.Status, l.Step, l.Next?.Action, l.Source, l.Owner, here.DayOf(l.CreatedAtUtc), l.Waits ? here.DaysSince(l.CreatedAtUtc) : null,
                spoken.TryGetValue(l.Id, out var at) ? here.DayOf(at) : null, l.Score, l.Reason, stopped.Contains(l.Id))).ToList(),
        };
    }

    /// <summary>Those whom nobody of the team has phoned, as far as anybody put it down. Whom the tracker says they tried to reach is left out by <see cref="LeadFacts.Tried"/>.</summary>
    private IQueryable<Lead> NotCalled(IQueryable<Lead> leads) => leads.Where(l => !l.IsConverted
        && !_db.Activities.Any(a => a.LeadId == l.Id && a.Type == "call" && (a.Direction != ActivityFacts.Inbound || a.Outcome == "connected")));

    /// <summary>What became of the leads of a group: how many got how far, and what was won with them.</summary>
    private async Task<Func<AssistantWorkGroup, List<LeadFacts>, AssistantWorkGroup>> OutcomesAsync(IReadOnlyCollection<LeadFacts> leads, Guid userId, Guid organizationId, Place here, CancellationToken ct)
    {
        var ids = leads.Where(l => l.DealId != null).Select(l => l.DealId!.Value).ToList();
        var won = await _db.Deals.AsNoTracking().VisibleTo(_db, userId, organizationId)
            .Where(d => ids.Contains(d.Id) && (d.IsWon == true || (d.IsWon == null && d.DealStage != null && d.DealStage.IsWon)))
            .Select(d => new { d.Id, d.Amount, d.Currency }).ToDictionaryAsync(d => (Guid?)d.Id, ct);
        return (group, of) =>
        {
            var deals = of.Where(l => l.DealId != null && won.ContainsKey(l.DealId)).Select(l => won[l.DealId]).ToList();
            return group with
            {
                // As the app's own funnel counts them (LeadOpsService).
                Outcome = new(of.Count(l => l.IsConverted || LeadStatusVocabulary.ReachedStage(l.Status, "Contract Pending")), of.Count(l => l.IsConverted), deals.Count,
                    Sum(deals.Select(d => (string.IsNullOrWhiteSpace(d.Currency) ? here.Currency : d.Currency.Trim().ToUpperInvariant(), d.Amount)))),
            };
        };
    }

    /// <summary>Those of them who have asked not to be contacted.</summary>
    private Task<HashSet<Guid>> StoppedAsync(IEnumerable<LeadFacts> leads, Guid organizationId, CancellationToken ct) =>
        DoNotContactRules.LeadsAsync(_db, organizationId, leads.Select(l => l.Id).ToList(), ct);

    /// <summary>These leads, with what their status and tracker say together: whether each is lost, where it is, and what to do next.</summary>
    private static async Task<List<LeadFacts>> JudgedAsync(IQueryable<Lead> leads, Place here, CancellationToken ct)
    {
        var rows = await leads.Select(FactsOfLead).ToListAsync(ct);
        var today = here.DayOf(here.Now);
        foreach (var lead in rows)
        {
            if (string.IsNullOrWhiteSpace(lead.Town)) lead.Town = null;
            if (string.IsNullOrWhiteSpace(lead.Source)) lead.Source = null;
            lead.State = lead.IsConverted ? "converted" : LeadStatusDerivation.IsLost(lead.Status, lead.PipelineState) ? "lost" : "open";
            if (lead.State == "open") lead.Step = LeadTracker.Steps[LeadPhases.Current(lead.PipelineState) - 1].Name;
            else if (LeadStatusDerivation.DeriveStage(LeadStatusDerivation.ParsePipeline(lead.PipelineState)) is { Terminal: true } said && lead.State == "lost")
                (lead.Step, lead.Reason) = (LeadTracker.Steps[said.Phase - 1].Name, LeadTracker.LossReason(lead.PipelineState));
            // One lost by its status alone has nothing on its tracker, which would say to call them for the first time.
            if (lead.Step != null)
                lead.Next = LeadNextStep.For(lead.PipelineState, lead.IsConverted, lead.LastContactedAt is DateTime spoke ? here.DayOf(spoke) : null, today);
        }
        return rows;
    }
}
