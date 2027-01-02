using System.Globalization;
using System.Text;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantFigures"/>
public sealed partial class AssistantFigures : IAssistantFigures
{
    private const string Nobody = "Nobody";
    private const string NotRecorded = "Not recorded";

    private readonly AppDbContext _db;
    private readonly IRecapEmails _recaps;

    public AssistantFigures(AppDbContext db, IRecapEmails recaps)
    {
        _db = db;
        _recaps = recaps;
    }

    // ── the recap ────────────────────────────────────────────────────────────

    public async Task<Result<RecapLook>> RecapAsync(Guid organizationId, Guid userId, RecapQuestion question, CancellationToken ct = default)
    {
        if (LookInput.Choice("recap", question.Every ?? "", ["Day", "Week", "Month"], out var every) is { } unknown) return unknown;
        var frequency = every switch { "Day" => RecapFrequencies.Daily, "Week" => RecapFrequencies.Weekly, _ => RecapFrequencies.Monthly };
        var zone = await ZoneAsync(organizationId, ct);
        var now = DateTime.UtcNow;
        var period = RecapPeriods.LatestDue(frequency, now, zone);
        if (question.From != null)
        {
            if (LookInput.Moment("from", question.From, zone, out var at) is { } wrong) return wrong;
            if (at > now) return DomainErrors.AssistantLook.Invalid("\"from\" is still to come.");
            period = RecapPeriods.Holding(frequency, RegionalSettings.TodayIn(zone, at), zone);
        }

        var figures = await _recaps.FiguresAsync(organizationId, userId, period, now, ct);
        return new RecapLook(every!.ToLowerInvariant(), period.FirstDay, period.LastDay, figures.Previous.FirstDay, figures.Previous.LastDay, period.ToUtc > now,
            figures.Sales, figures.Sales?.PipelineNow.Select((count, step) => new LookGroup(LeadTracker.Steps[step].Name, count)).ToList(), figures.NewMembers, figures.Club);
    }

    // ── why leads and deals were lost ────────────────────────────────────────

    private sealed record Loss(DateTime When, string? Reason, string? Said, bool ByUs, Guid? Owner, string? Step, decimal? Amount, string? Currency);

    public async Task<Result<LossReasons>> ReasonsAsync(Guid organizationId, Guid userId, ReasonsQuestion question, CancellationToken ct = default)
    {
        if (LookInput.Choice("question", question.Of ?? "", ["Leads", "Deals"], out var of) is { } unknown) return unknown;
        string? groupBy = null;
        if (question.GroupBy != null && LookInput.Choice("grouping", question.GroupBy, ["Month", "Owner", "Step"], out groupBy) is { } ungrouped) return ungrouped;
        if (question.From == null) return DomainErrors.AssistantLook.Invalid("Say \"from\" which day on they were lost.");
        var zone = await ZoneAsync(organizationId, ct);
        if (LookInput.Period(question.From, question.To, zone, out var from, out var to) is { } wrong) return wrong;

        var lost = of == "Leads" ? await LostLeadsAsync(organizationId, ct) : await LostDealsAsync(organizationId, userId, from, ct);
        lost = lost.Where(l => l.When >= from && (to == null || l.When < to)).OrderByDescending(l => l.When).ToList();

        List<LossGroup>? groups = null;
        if (groupBy != null)
        {
            var names = await NamesAsync(groupBy == "Owner" ? lost.Select(l => l.Owner) : [], ct);
            // Two colleagues can have the same name.
            (Guid? Id, string Name) Key(Loss l) => groupBy switch
            {
                "Month" => (null, TimeZoneInfo.ConvertTimeFromUtc(l.When, zone).ToString("yyyy-MM", CultureInfo.InvariantCulture)),
                "Owner" => l.Owner is Guid id && names.TryGetValue(id, out var name) ? (id, name) : (null, Nobody),
                _ => (null, l.Step ?? NotRecorded),
            };
            var all = lost.GroupBy(Key).Select(g => new LossGroup(g.Key.Name, g.Count(), Worth(g), g.Count(l => l.Reason == null), Reasons(g), g.Key.Id));
            groups = (groupBy == "Month" ? all.OrderBy(g => g.Key, StringComparer.Ordinal) : all.OrderByDescending(g => g.Count).ThenBy(g => g.Key, StringComparer.Ordinal)).ToList();
        }

        return new LossReasons(of!.ToLowerInvariant(), from, to, lost.Count, lost.Count(l => l.Reason == null), Reasons(lost),
            of == "Deals" ? Worth(lost) ?? new Dictionary<string, decimal>() : null, Worth(lost.Where(l => l.Reason == null)), of == "Deals" ? lost.Count(l => l.Amount == null) : null,
            groups?.Take(LookInput.MostGroups).ToList(), Math.Max(0, (groups?.Count ?? 0) - LookInput.MostGroups));
    }

    /// <summary>What they were worth, by currency; null when none has an amount, as leads never have.</summary>
    private static Dictionary<string, decimal>? Worth(IEnumerable<Loss> lost) => SumsOf(lost.Select(l => (l.Amount, l.Currency)));

    private static Dictionary<string, decimal>? SumsOf(IEnumerable<(decimal? Amount, string? Currency)> deals)
    {
        var sums = deals.Where(d => d.Amount != null).GroupBy(d => d.Currency!).OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => Math.Round(g.Sum(d => d.Amount!.Value), 2));
        return sums.Count == 0 ? null : sums;
    }

    private static List<LossReason> Reasons(IEnumerable<Loss> lost) => lost.Where(l => l.Reason != null)
        .GroupBy(l => (l.ByUs, Reason: l.Reason!.ToUpperInvariant()))
        .Select(g => new LossReason(g.First().Reason!, g.Key.ByUs, g.Count(), Worth(g), g.Select(l => l.Said).OfType<string>().Distinct().Take(5).ToList()))
        .OrderByDescending(r => r.Count).ThenBy(r => r.Reason, StringComparer.Ordinal)
        .Take(LookInput.MostGroups).ToList();

    /// <summary>
    /// Leads whose status or tracker says that they are lost, since their status last went there (one that
    /// came in lost, since then), with the reason and the step their page gives.
    /// </summary>
    private async Task<List<Loss>> LostLeadsAsync(Guid organizationId, CancellationToken ct)
    {
        var leads = await _db.Leads.Where(l => l.OrganizationId == organizationId && !l.IsConverted)
            .Select(l => new { l.Id, l.Status, l.PipelineState, Owner = l.AssignedToUserId ?? l.UserId, l.CreatedAtUtc }).ToListAsync(ct);
        var moves = await _db.LeadStatusEvents.Where(e => e.OrganizationId == organizationId)
            .Select(e => new { e.LeadId, e.ToStatus, e.ChangedAtUtc }).ToListAsync(ct);
        var since = moves.Where(m => LeadStatusVocabulary.IsLost(m.ToStatus)).GroupBy(m => m.LeadId).ToDictionary(g => g.Key, g => g.Max(m => m.ChangedAtUtc));

        var lost = new List<Loss>();
        foreach (var lead in leads)
        {
            var end = LeadStatusDerivation.DeriveStage(LeadStatusDerivation.ParsePipeline(lead.PipelineState));
            if (!end.Terminal && !LeadStatusVocabulary.IsLost(lead.Status)) continue;
            var byUs = end.Stage == LeadStatusDerivation.Stage.Unqualified;
            var reason = LeadTracker.LossReason(lead.PipelineState);
            // A reason of their own words stands under "Other", as the report on Reports counts it.
            var known = byUs ? LeadTracker.RejectionReasons : LeadTracker.DropoutReasons;
            var own = reason != null && known.All(k => k.Name != reason);
            var step = end.Terminal ? (byUs ? null : ExplainedAt(lead.PipelineState)) ?? end.Phase : (int?)null;
            lost.Add(new Loss(since.GetValueOrDefault(lead.Id, lead.CreatedAtUtc), own ? known.Single(k => k.Id == "other").Name : reason, own ? reason : null, byUs,
                lead.Owner, step == null ? null : LeadTracker.Steps[step.Value - 1].Name, null, null));
        }
        return lost;
    }

    /// <summary>The step a customer's reason was recorded at, which the report counts it under even when a later one was filled in since.</summary>
    private static int? ExplainedAt(string? json)
    {
        try
        {
            using var tracker = JsonDocument.Parse(Encoding.UTF8.GetBytes(json ?? ""));
            return tracker.RootElement.TryGetProperty("dropoutReasonPhase", out var phase) && phase.ValueKind == JsonValueKind.Number
                && phase.TryGetInt32(out var step) && step >= 1 && step <= LeadPhases.Count ? step : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The deals this person sees that were lost, by the category or, without one, the words somebody closed
    /// them with. The step is the one a deal was at before it went to its pipeline's lost one.
    /// </summary>
    private async Task<List<Loss>> LostDealsAsync(Guid organizationId, Guid userId, DateTime from, CancellationToken ct)
    {
        var currency = await _db.Organizations.Where(o => o.Id == organizationId).Select(o => o.Currency).FirstAsync(ct);
        var rows = await _db.Deals.VisibleTo(_db, userId, organizationId).Where(d => d.IsWon == false && d.ClosedAtUtc >= from)
            .Select(d => new
            {
                When = d.ClosedAtUtc!.Value, d.ClosedReason, d.ClosedReasonCategory, Owner = d.AssigneeId ?? d.UserId, d.Amount, d.Currency,
                Step = d.DealStage != null ? d.DealStage.Name : d.Stage, IsLostStep = d.DealStage != null && d.DealStage.IsLost,
                Before = _db.DealStageChanges.Where(c => c.DealId == d.Id).OrderByDescending(c => c.ChangedAtUtc).Select(c => c.FromStageName).FirstOrDefault(),
            }).ToListAsync(ct);
        return rows.Select(d =>
        {
            var (category, words) = (Blank(d.ClosedReasonCategory), Blank(d.ClosedReason));
            return new Loss(d.When, category == null ? words : LookInput.Plain(category), category == null ? null : words, false, d.Owner, d.IsLostStep ? d.Before : d.Step,
                d.Amount, RegionalSettings.TryCurrency(d.Currency, out var code) ? code : currency);
        }).ToList();
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private async Task<Dictionary<Guid, string>> NamesAsync(IEnumerable<Guid?> people, CancellationToken ct)
    {
        var ids = people.OfType<Guid>().Distinct().ToList();
        return await _db.Users.Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
    }

    private async Task<TimeZoneInfo> ZoneAsync(Guid organizationId, CancellationToken ct) =>
        RegionalSettings.ZoneOf(await _db.Organizations.Where(o => o.Id == organizationId).Select(o => o.TimeZone).FirstAsync(ct));
}
