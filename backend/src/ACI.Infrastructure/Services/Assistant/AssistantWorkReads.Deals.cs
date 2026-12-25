using System.Text.RegularExpressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantWorkReads
{
    private const string NoStage = "No stage", NoCompany = "No company", NoReason = "No reason given";

    private sealed class DealFacts
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public decimal? Amount { get; init; }
        public string? Currency { get; init; }
        public Guid? CompanyId { get; init; }
        public string? Company { get; init; }
        public string? CompanyIs { get; init; }
        public string? Town { get; init; }
        public string? Contact { get; init; }
        public Guid? OwnerId { get; init; }
        public string? Owner { get; init; }
        public Guid MakerId { get; init; }
        public string? Maker { get; init; }
        public Guid? PipelineId { get; set; }
        public Guid? StageId { get; set; }
        public string? Stage { get; set; }
        public string? Pipeline { get; set; }
        public bool? IsWon { get; set; }
        public DateTime? ExpectedCloseDateUtc { get; init; }
        public DateTime? ClosedAtUtc { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public string? ReasonText { get; init; }
        public string? ReasonCategory { get; init; }

        public string State => IsWon switch { true => "won", false => "lost", _ => "open" };
        public string Reason => string.IsNullOrWhiteSpace(ReasonCategory) ? string.IsNullOrWhiteSpace(ReasonText) ? NoReason : ReasonText.Trim() : InWords(ReasonCategory);

        /// <summary>"No decision" for the "NoDecision" or "no_decision" that a category is kept as.</summary>
        private static string InWords(string category)
        {
            var words = Regex.Replace(category.Trim().Replace('_', ' '), "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
            return char.ToUpperInvariant(words[0]) + words[1..];
        }
    }

    public async Task<Result<AssistantWorkList<AssistantDealRow>>> DealsAsync(Guid userId, Guid organizationId, AssistantDealQuery query, CancellationToken ct = default)
    {
        var asked = new Asked(query);
        var here = await PlaceAsync(organizationId, ct);
        var (pipelines, stages) = await BoardAsync(organizationId, ct);

        var sort = asked.Word("sort", query.Sort, "closing", "amount", "newest", "oldest", "quiet") ?? (query.Quiet == true ? "quiet" : "closing");
        var groupBy = asked.Word("group", query.GroupBy, "stage", "pipeline", "state", "owner", "company", "loss_reason", "month");
        var inPipelines = asked.Pick("pipeline", query.Pipeline, pipelines, p => p.Name, p => p.Id);
        var inStages = asked.Pick("stage", query.Stage, [.. stages.Select(s => (s.Id, s.Name)), (null, NoStage)], s => s.Name, s => s.Id);
        var aboutReasons = query.LossReason != null || groupBy == "loss_reason";
        var visible = _db.Deals.AsNoTracking().VisibleTo(_db, userId, organizationId);
        // Every currency and every reason there is: one that the other filters leave nobody with is not one that nobody knows.
        string CurrencyOf(DealFacts d) => here.CurrencyOf(d.Currency);
        var inCurrency = string.IsNullOrWhiteSpace(query.Currency) ? null
            : asked.Pick("currency", query.Currency, (await visible.Select(d => d.Currency).Distinct().ToListAsync(ct)).Append(null).Select(here.CurrencyOf).Distinct().Order().ToList(), c => c);
        var reasons = string.IsNullOrWhiteSpace(query.LossReason) ? null
            : asked.PickTyped("reason", query.LossReason,
                (await visible.Where(d => d.IsWon == false || (d.IsWon == null && d.DealStage != null && d.DealStage.IsLost)).Select(d => new DealFacts { ReasonText = d.ClosedReason, ReasonCategory = d.ClosedReasonCategory }).ToListAsync(ct))
                    .SelectMany(d => new[] { d.Reason, d.ReasonText ?? "" }).Where(r => r != "").Append(NoReason).Distinct().ToList(),
                NoReason, "No deal was lost here with a reason written down.");
        // A question about the past, about a stage that closes a deal, or about these very deals, is about the closed ones too.
        var aboutClosed = groupBy == "state" || query.Ids != null || (query.ClosedFrom ?? query.ClosedTo ?? query.CreatedFrom ?? query.CreatedTo) != null
            || stages.Any(s => (s.Won || s.Lost) && inStages?.Contains((s.Id, s.Name)) == true);
        var state = asked.Word("state", query.State, "open", "won", "lost", "all") ?? (aboutReasons ? "lost" : query.Quiet != null ? "open" : aboutClosed ? "all" : "open");
        if (aboutReasons && state != "lost") asked.Refuse(DomainErrors.AssistantDoor.Unanswerable("Only lost deals have a reason. Ask for the lost ones."));
        if (query.Quiet != null && state != "open") asked.Refuse(DomainErrors.AssistantDoor.Unanswerable("Only an open deal goes quiet. Leave the state out."));
        asked.InOrder("amountFrom", query.AmountFrom, "amountTo", query.AmountTo);
        asked.InOrder("closesFrom", query.ClosesFrom, "closesTo", query.ClosesTo);
        asked.InOrder("closedFrom", query.ClosedFrom, "closedTo", query.ClosedTo);
        asked.InOrder("createdFrom", query.CreatedFrom, "createdTo", query.CreatedTo);

        var deals = visible;
        if (asked.Ids(query.Ids) is { } ids) deals = deals.Where(d => ids.Contains(d.Id));
        // One rule for everybody, as for one's own on the board: also what somebody made and gave to nobody.
        var owner = MatchKeys.Fold(query.Owner);
        if (owner == "nobody") deals = deals.Where(d => d.AssigneeId == null);
        else if (owner != "" && (owner == "me" ? userId : await ColleagueAsync(asked, owner, organizationId, ct)) is Guid whose) deals = deals.Where(WorkScope.DealOf(whose));
        if (!string.IsNullOrWhiteSpace(query.Company))
        {
            var companies = (await _db.Companies.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => (Id: (Guid?)c.Id, c.Name));
            var named = asked.Pick<(Guid? Id, string Name)>("company", query.Company, [.. companies, (null, NoCompany)], c => c.Name, c => c.Id)!.Select(c => c.Id).ToList();
            deals = deals.Where(d => named.Contains(d.CompanyId ?? d.Contact!.CompanyId));
        }
        if (query.AmountFrom is decimal least) deals = deals.Where(d => d.Amount >= least);
        if (query.AmountTo is decimal most) deals = deals.Where(d => d.Amount <= most);
        // The day a deal should close is kept as that day's UTC midnight; what happened has a moment.
        if (query.ClosesFrom is DateOnly closesFrom) { var from = closesFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); deals = deals.Where(d => d.ExpectedCloseDateUtc >= from); }
        if (query.ClosedFrom is DateOnly closedFrom) { var from = here.Start(closedFrom); deals = deals.Where(d => d.ClosedAtUtc >= from); }
        if (query.ClosedTo is DateOnly closedTo) { var end = here.Start(closedTo.AddDays(1)); deals = deals.Where(d => d.ClosedAtUtc < end); }
        if (query.CreatedFrom is DateOnly createdFrom) { var from = here.Start(createdFrom); deals = deals.Where(d => d.CreatedAtUtc >= from); }
        if (query.CreatedTo is DateOnly createdTo) { var end = here.Start(createdTo.AddDays(1)); deals = deals.Where(d => d.CreatedAtUtc < end); }
        if (query.QuietSince is DateOnly quietSince) deals = deals.IdleSince(_db, here.Start(quietSince), userId, organizationId);
        if (asked.Refusal is { } refusal) return refusal;

        var rows = await deals.Select(d => new DealFacts
        {
            Id = d.Id,
            Name = d.Name,
            Amount = d.Amount,
            Currency = d.Currency,
            // A deal that names no company is with that of its contact.
            CompanyId = d.CompanyId ?? (d.Contact != null ? d.Contact.CompanyId : null),
            Company = d.Company != null ? d.Company.Name : d.Contact != null && d.Contact.Company != null ? d.Contact.Company.Name : null,
            CompanyIs = d.CompanyId == null && d.Contact != null && d.Contact.CompanyId != null ? "their contact's" : null,
            Town = d.Company != null ? d.Company.Location : d.Contact != null && d.Contact.Company != null ? d.Contact.Company.Location : null,
            Contact = d.Contact != null ? d.Contact.Name : null,
            OwnerId = d.AssigneeId,
            Owner = d.Assignee != null ? d.Assignee.Name : null,
            MakerId = d.UserId,
            Maker = d.User.Name,
            PipelineId = d.PipelineId,
            StageId = d.DealStageId,
            Stage = d.Stage,
            IsWon = d.IsWon,
            ExpectedCloseDateUtc = d.ExpectedCloseDateUtc,
            ClosedAtUtc = d.ClosedAtUtc,
            CreatedAtUtc = d.CreatedAtUtc,
            ReasonText = d.ClosedReason,
            ReasonCategory = d.ClosedReasonCategory,
        }).ToListAsync(ct);
        foreach (var row in rows) PutOnBoard(row, pipelines, stages);

        var fitting = rows.Where(d => (state == "all" || d.State == state)
            && (inCurrency == null || inCurrency.Contains(CurrencyOf(d)))
            && (inPipelines == null || inPipelines.Any(p => p.Id == d.PipelineId))
            && (inStages == null || inStages.Contains((d.StageId, d.Stage ?? NoStage)))
            && (reasons == null || reasons.Contains(MatchKeys.Fold(d.Reason)) || reasons.Contains(MatchKeys.Fold(d.ReasonText)))).ToList();

        // When each was last touched is only needed for a list, and to say which of them are quiet.
        var pace = query.Take == null && groupBy != null && query.Quiet == null ? [] : await deals.PaceOf(_db, userId, organizationId).ToDictionaryAsync(p => p.DealId, ct);
        if (query.Quiet is bool quiet) fitting = fitting.Where(d => StaleDeals.IsStale(d.IsWon == null, pace[d.Id].IdleSinceUtc, DaysOf(d.PipelineId), here.Now) == quiet).ToList();
        int DaysOf(Guid? pipeline) => StaleDeals.DaysFor(pipelines.FirstOrDefault(p => p.Id == pipeline)?.QuietDays, here.QuietDays);

        DateOnly? ClosesOn(DealFacts d) => d.ExpectedCloseDateUtc is DateTime day ? DateOnly.FromDateTime(day) : null;
        bool HasWords(DealFacts d) => asked.Words.AreIn(d.Name, d.Company, d.Town, d.Contact, d.Owner);
        var found = fitting.Where(d => (query.ClosesTo == null || ClosesOn(d) <= query.ClosesTo) && HasWords(d)).ToList();
        asked.Say(asked.Words.Left(found.Count));
        if (found.Count == 0)
        {
            if (inCurrency != null || reasons is { Count: > 0 }) asked.Say($"There are deals {(reasons is { Count: > 0 } ? "that were lost for this reason" : "in this currency")}, but none that the other filters leave.");
            if (owner != "me" && !await _db.OrganizationMembers.Where(m => m.OrganizationId == organizationId && m.UserId == userId).AnyAsync(DealVisibility.SeesAllDeals, ct))
                asked.Say("A deal that a colleague marked as private is never shown or counted here.");
        }
        // Whoever asks about a month in which nothing closes wants to know when something does.
        var later = query.ClosesTo == null || state != "open" ? [] : fitting.Where(d => ClosesOn(d) > query.ClosesTo && HasWords(d)).ToList();

        DateOnly? ClosedOn(DealFacts d) => d.IsWon != null && d.ClosedAtUtc is DateTime at ? here.DayOf(at) : null;
        // Two pipelines can each have a stage of the same name.
        string StageOf(DealFacts d) => d.Stage == null ? NoStage : stages.Count(s => DealStageMoves.SameName(s.Name, d.Stage)) > 1 ? $"{d.Stage} ({d.Pipeline})" : d.Stage;
        IReadOnlyDictionary<string, decimal> Money(IEnumerable<DealFacts> of) => Sum(of.Select(d => (CurrencyOf(d), d.Amount)));

        var answer = new AssistantWorkList<AssistantDealRow>(found.Count, asked.Page, null)
        {
            State = state, Sum = Money(found), WithoutAmount = found.Count(d => d.Amount == null), GivenToNobody = found.Count(d => d.OwnerId == null), Note = asked.Note,
            Later = later.Count == 0 ? null : new(later.Count, Money(later), later.Min(d => ClosesOn(d)!.Value)),
            AllHave = AllHave(found, ("state", d => d.State), ("stage", d => d.Stage), ("pipeline", d => d.Pipeline), ("owner", d => d.Owner ?? "nobody")),
            QuietAfter = query.Quiet == null ? null : pipelines.DefaultIfEmpty(new(default, "All deals", null)).DistinctBy(p => p.Name).ToDictionary(p => p.Name, p => DaysOf(p.Id) is > 0 and var days ? $"{days} days" : "never"),
        };
        // A franc and a euro are never compared: first the currency that most of the money is in.
        var currencies = answer.Sum!.Keys.ToList();
        decimal[] Worth(List<DealFacts> of) { var sum = Money(of); return currencies.Select(c => sum.GetValueOrDefault(c)).ToArray(); }
        if (groupBy != null)
        {
            var monthOf = state switch { "open" => "closes", "all" => "created", _ => "closedOn" };
            var byStage = groupBy == "stage" && sort != "amount";
            var (groups, more) = Grouped(asked, found, d => groupBy switch
            {
                "stage" => (d.StageId, StageOf(d)),
                "pipeline" => (d.PipelineId, d.Pipeline ?? "No pipeline"),
                "state" => (null, d.State),
                "owner" => d.OwnerId is Guid given ? (given, d.Owner ?? "?") : (d.MakerId, d.Maker ?? "?"),
                "company" => (d.CompanyId, d.Company ?? NoCompany),
                "loss_reason" => (null, d.Reason),
                _ => (null, MonthOf(monthOf switch { "closes" => ClosesOn(d), "created" => here.DayOf(d.CreatedAtUtc), _ => ClosedOn(d) })),
            }, months: groupBy == "month", (group, of) => group with { Sum = Money(of), GivenToNobody = groupBy == "owner" ? of.Count(d => d.OwnerId == null) : null },
                worth: sort == "amount" && groupBy != "month" ? Worth : null,
                inOrder: byStage ? (id, name) => stages.TakeWhile(s => s.Id != id || (id == null && !DealStageMoves.SameName(s.Name, name))).Count() : null);
            answer = answer with { Groups = groups, MoreGroups = more, MonthOf = groupBy == "month" ? monthOf : null, Order = byStage && groups.Count > 1 ? StageOrder : null };
            if (query.Take == null) return answer;
        }
        if (asked.Take == 0) return answer;

        var page = PageOf(asked, (sort switch
        {
            "amount" => found.OrderBy(d => d.Amount == null).ThenBy(d => currencies.IndexOf(CurrencyOf(d))).ThenByDescending(d => d.Amount),
            "newest" => found.OrderByDescending(d => d.CreatedAtUtc),
            "oldest" => found.OrderBy(d => d.CreatedAtUtc),
            "quiet" => found.OrderBy(d => pace[d.Id].IdleSinceUtc),
            // The last ones that were won or lost, else the next ones that should be.
            _ when state is "won" or "lost" => found.OrderByDescending(d => d.ClosedAtUtc ?? DateTime.MinValue),
            _ => found.OrderBy(d => d.ExpectedCloseDateUtc ?? DateTime.MaxValue),
        }).ThenBy(d => d.Id));

        var listed = page.Select(d => d.Id).ToList();
        var spoken = await LastTalks.OfDealsAsync(_db, listed, userId, organizationId, here.Zone, ct);
        var moves = (await _db.DealStageChanges.AsNoTracking().Where(c => listed.Contains(c.DealId)).Select(c => new { c.DealId, c.ChangedAtUtc, Who = c.ChangedByUser.Name }).ToListAsync(ct)).ToLookup(c => (c.DealId, c.ChangedAtUtc), c => c.Who);
        return answer with
        {
            Items = page.Select(d =>
            {
                var entered = d.IsWon == null ? pace[d.Id].StageEnteredAtUtc : null;
                return new AssistantDealRow(
                    d.Id, d.Name, d.Company, d.CompanyIs, d.Town, d.Contact, d.Amount, CurrencyOf(d), d.Stage, d.Pipeline, d.State, d.Owner, d.OwnerId == null ? d.Maker : null,
                    ClosesOn(d), ClosedOn(d), here.DayOf(d.CreatedAtUtc),
                    entered is DateTime since ? here.DayOf(since) : null, entered is DateTime at ? (int)(here.Now - at).TotalDays : null, entered is DateTime moved ? moves[(d.Id, moved)].FirstOrDefault() : null,
                    spoken[d.Id].In(here.Zone), here.DayOf(pace[d.Id].IdleSinceUtc),
                    d.IsWon == false && d.Reason != NoReason ? d.ReasonText?.Trim() is { Length: > 0 } text ? text : d.Reason : null);
            }).ToList(),
        };
    }

    // "Offer sent 10, Date held 6" was read as if ten of them had an offer.
    private const string StageOrder = "The groups stand in the order of the pipeline. A deal at a later stage is past the earlier ones: how many had an offer, for example, is that stage and all after it.";

    /// <param name="QuietDays">After how many days its deals go quiet, when it does not go by the workspace's.</param>
    private sealed record BoardPipeline(Guid Id, string Name, int? QuietDays);

    private sealed record BoardStage(Guid? Id, Guid? PipelineId, string Name, bool Won, bool Lost);

    private async Task<(IReadOnlyList<BoardPipeline> Pipelines, IReadOnlyList<BoardStage> Stages)> BoardAsync(Guid organizationId, CancellationToken ct)
    {
        var pipelines = await _db.Pipelines.AsNoTracking().Where(p => p.OrganizationId == organizationId)
            .OrderBy(p => p.DisplayOrder).ThenBy(p => p.Name).Select(p => new BoardPipeline(p.Id, p.Name, p.StaleDealDays)).ToListAsync(ct);
        if (pipelines.Count == 0)
            return (pipelines, DealBoardService.DefaultStages.Select(name => new BoardStage(null, null, name, name == "Closed Won", name == "Closed Lost")).ToList());
        var stages = await _db.DealStages.AsNoTracking().Where(s => s.Pipeline.OrganizationId == organizationId)
            .OrderBy(s => s.Pipeline.DisplayOrder).ThenBy(s => s.Pipeline.Name).ThenBy(s => s.DisplayOrder).ThenBy(s => s.Name).Select(s => new BoardStage(s.Id, s.PipelineId, s.Name, s.IsWon, s.IsLost)).ToListAsync(ct);
        return (pipelines, stages);
    }

    /// <summary>
    /// Where the board shows a deal (DealBoardService), for all pipelines at once: one known only by
    /// its stage's name is at the first stage of that name in its pipeline, or in the first pipeline
    /// when it names none, and one without an outcome of its own has its stage's.
    /// </summary>
    private static void PutOnBoard(DealFacts deal, IReadOnlyList<BoardPipeline> pipelines, IReadOnlyList<BoardStage> stages)
    {
        var pipeline = deal.PipelineId ?? pipelines.FirstOrDefault()?.Id;
        var stage = deal.StageId is Guid id
            ? stages.FirstOrDefault(s => s.Id == id)
            : stages.FirstOrDefault(s => s.PipelineId == pipeline && DealStageMoves.SameName(s.Name, deal.Stage));
        deal.PipelineId = stage?.PipelineId ?? pipeline;
        deal.Pipeline = pipelines.FirstOrDefault(p => p.Id == deal.PipelineId)?.Name;
        deal.StageId = stage?.Id;
        deal.Stage = stage?.Name;
        deal.IsWon ??= stage is { Won: true } ? true : stage is { Lost: true } ? false : null;
    }
}
