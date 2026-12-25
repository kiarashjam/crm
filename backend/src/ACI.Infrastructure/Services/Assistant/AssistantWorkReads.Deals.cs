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
        public string? Town { get; init; }
        public string? Contact { get; init; }
        public Guid? OwnerId { get; init; }
        public string? Owner { get; init; }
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

        var sort = asked.Word("sort", query.Sort, "closing", "amount", "newest", "oldest", "quiet") ?? "closing";
        var groupBy = asked.Word("group", query.GroupBy, "stage", "pipeline", "state", "owner", "company", "loss_reason", "month");
        var inPipelines = asked.Pick("pipeline", query.Pipeline, pipelines, p => p.Name, p => p.Id);
        var inStages = asked.Pick("stage", query.Stage, [.. stages.Select(s => (s.Id, s.Name)), (null, NoStage)], s => s.Name, s => s.Id);
        var aboutReasons = query.LossReason != null || groupBy == "loss_reason";
        // A question about the past, about a stage that closes a deal, or about these very deals, is about the closed ones too.
        var aboutClosed = groupBy == "state" || query.Ids != null || (query.ClosedFrom ?? query.ClosedTo ?? query.CreatedFrom ?? query.CreatedTo) != null
            || stages.Any(s => (s.Won || s.Lost) && inStages?.Contains((s.Id, s.Name)) == true);
        var state = asked.Word("state", query.State, "open", "won", "lost", "all") ?? (aboutReasons ? "lost" : aboutClosed ? "all" : "open");
        if (aboutReasons && state != "lost") asked.Refuse(DomainErrors.AssistantDoor.Unanswerable("Only lost deals have a reason. Ask for the lost ones."));
        asked.InOrder("amountFrom", query.AmountFrom, "amountTo", query.AmountTo);
        asked.InOrder("closesFrom", query.ClosesFrom, "closesTo", query.ClosesTo);
        asked.InOrder("closedFrom", query.ClosedFrom, "closedTo", query.ClosedTo);
        asked.InOrder("createdFrom", query.CreatedFrom, "createdTo", query.CreatedTo);

        var deals = _db.Deals.AsNoTracking().VisibleTo(_db, userId, organizationId);
        if (asked.Ids(query.Ids) is { } ids) deals = deals.Where(d => ids.Contains(d.Id));
        // As the board's own filters: mine holds what I made and gave to nobody.
        var owner = MatchKeys.Fold(query.Owner);
        if (owner == "me") deals = deals.Where(WorkScope.DealOf(userId));
        else if (owner == "nobody") deals = deals.Where(d => d.AssigneeId == null);
        else if (owner != "")
        {
            var colleague = await ColleagueAsync(asked, owner, organizationId, ct);
            deals = deals.Where(d => d.AssigneeId == colleague);
        }
        if (!string.IsNullOrWhiteSpace(query.Company))
        {
            var companies = (await _db.Companies.AsNoTracking().OrderBy(c => c.Name).Select(c => new { c.Id, c.Name }).ToListAsync(ct)).Select(c => (Id: (Guid?)c.Id, c.Name));
            var named = asked.Pick<(Guid? Id, string Name)>("company", query.Company, [.. companies, (null, NoCompany)], c => c.Name, c => c.Id)!.Select(c => c.Id).ToList();
            deals = deals.Where(d => named.Contains(d.CompanyId));
        }
        if (query.AmountFrom is decimal least) deals = deals.Where(d => d.Amount >= least);
        if (query.AmountTo is decimal most) deals = deals.Where(d => d.Amount <= most);
        // The day a deal should close is kept as that day's UTC midnight; what happened has a moment.
        if (query.ClosesFrom is DateOnly closesFrom) { var from = closesFrom.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); deals = deals.Where(d => d.ExpectedCloseDateUtc >= from); }
        if (query.ClosesTo is DateOnly closesTo) { var end = closesTo.AddDays(1).ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc); deals = deals.Where(d => d.ExpectedCloseDateUtc < end); }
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
            CompanyId = d.CompanyId,
            Company = d.Company != null ? d.Company.Name : null,
            Town = d.Company != null ? d.Company.Location : null,
            Contact = d.Contact != null ? d.Contact.Name : null,
            OwnerId = d.AssigneeId,
            Owner = d.Assignee != null ? d.Assignee.Name : null,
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

        var found = rows.Where(d => (state == "all" || d.State == state)
            && (inPipelines == null || inPipelines.Any(p => p.Id == d.PipelineId))
            && (inStages == null || inStages.Contains((d.StageId, d.Stage ?? NoStage)))
            && asked.WordsAreIn(d.Name, d.Company, d.Town, d.Contact, d.Owner)).ToList();
        var reasons = asked.PickTyped("reason", query.LossReason, found.SelectMany(d => new[] { d.Reason, d.ReasonText ?? "" }).Where(r => r != "").Distinct().ToList());
        if (asked.Refusal is { } unknown) return unknown;
        if (reasons != null) found = found.Where(d => reasons.Contains(MatchKeys.Fold(d.Reason)) || reasons.Contains(MatchKeys.Fold(d.ReasonText))).ToList();

        string CurrencyOf(DealFacts d) => string.IsNullOrWhiteSpace(d.Currency) ? here.Currency : d.Currency.Trim().ToUpperInvariant();
        DateOnly? ClosesOn(DealFacts d) => d.ExpectedCloseDateUtc is DateTime day ? DateOnly.FromDateTime(day) : null;
        DateOnly? ClosedOn(DealFacts d) => d.IsWon != null && d.ClosedAtUtc is DateTime at ? here.DayOf(at) : null;
        // Two pipelines can each have a stage of the same name.
        string StageOf(DealFacts d) => d.Stage == null ? NoStage : stages.Count(s => DealStageMoves.SameName(s.Name, d.Stage)) > 1 ? $"{d.Stage} ({d.Pipeline})" : d.Stage;
        IReadOnlyDictionary<string, decimal> Money(IEnumerable<DealFacts> of) => Sum(of.Select(d => (CurrencyOf(d), d.Amount)));

        var answer = new AssistantWorkList<AssistantDealRow>(found.Count, asked.Page, null) { State = state, Sum = Money(found), WithoutAmount = found.Count(d => d.Amount == null) };
        if (groupBy != null)
        {
            var monthOf = state switch { "open" => "closes", "all" => "created", _ => "closedOn" };
            var (groups, more) = Grouped(found, d => groupBy switch
            {
                "stage" => (d.StageId, StageOf(d)),
                "pipeline" => (d.PipelineId, d.Pipeline ?? "No pipeline"),
                "state" => (null, d.State),
                "owner" => (d.OwnerId, d.Owner ?? "Nobody"),
                "company" => (d.CompanyId, d.Company ?? NoCompany),
                "loss_reason" => (null, d.Reason),
                _ => (null, MonthOf(monthOf switch { "closes" => ClosesOn(d), "created" => here.DayOf(d.CreatedAtUtc), _ => ClosedOn(d) })),
            }, months: groupBy == "month", Money);
            answer = answer with { Groups = groups, MoreGroups = more, MonthOf = groupBy == "month" ? monthOf : null };
            if (query.Take == null) return answer;
        }

        var pace = await deals.PaceOf(_db, userId, organizationId).ToDictionaryAsync(p => p.DealId, ct);
        var page = (sort switch
        {
            "amount" => found.OrderByDescending(d => d.Amount ?? decimal.MinValue),
            "newest" => found.OrderByDescending(d => d.CreatedAtUtc),
            "oldest" => found.OrderBy(d => d.CreatedAtUtc),
            "quiet" => found.OrderBy(d => pace[d.Id].IdleSinceUtc),
            // The last ones that were won or lost, else the next ones that should be.
            _ when state is "won" or "lost" => found.OrderByDescending(d => d.ClosedAtUtc ?? DateTime.MinValue),
            _ => found.OrderBy(d => d.ExpectedCloseDateUtc ?? DateTime.MaxValue),
        }).ThenBy(d => d.Id).Skip((asked.Page - 1) * asked.Take).Take(asked.Take).ToList();

        var shown = page.Select(d => (Guid?)d.Id).ToList();
        var spoken = await _db.Activities.AsNoTracking()
            .Where(a => a.OrganizationId == organizationId && shown.Contains(a.DealId) && ContactTypes.Contains(a.Type))
            .GroupBy(a => a.DealId)
            .Select(g => new { DealId = g.Key!.Value, At = g.Max(a => a.OccurredAtUtc) })
            .ToDictionaryAsync(s => s.DealId, s => s.At, ct);
        return answer with
        {
            Items = page.Select(d => new AssistantDealRow(
                d.Id, d.Name, d.Company, d.Contact, d.Amount, CurrencyOf(d), d.Stage, d.Pipeline, d.State, d.Owner,
                ClosesOn(d), ClosedOn(d), here.DayOf(d.CreatedAtUtc),
                d.IsWon == null && pace[d.Id].StageEnteredAtUtc is DateTime entered ? here.DaysSince(entered) : null,
                spoken.TryGetValue(d.Id, out var at) ? here.DayOf(at) : null,
                here.DayOf(pace[d.Id].IdleSinceUtc),
                d.IsWon == false && d.Reason != NoReason ? d.ReasonText?.Trim() is { Length: > 0 } text ? text : d.Reason : null)).ToList(),
        };
    }

    private sealed record BoardPipeline(Guid Id, string Name);

    private sealed record BoardStage(Guid? Id, Guid? PipelineId, string Name, bool Won, bool Lost);

    private async Task<(IReadOnlyList<BoardPipeline> Pipelines, IReadOnlyList<BoardStage> Stages)> BoardAsync(Guid organizationId, CancellationToken ct)
    {
        var pipelines = await _db.Pipelines.AsNoTracking().Where(p => p.OrganizationId == organizationId)
            .OrderBy(p => p.DisplayOrder).ThenBy(p => p.Name).Select(p => new BoardPipeline(p.Id, p.Name)).ToListAsync(ct);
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
