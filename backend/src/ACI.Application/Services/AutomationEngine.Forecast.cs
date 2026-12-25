using System.Text.RegularExpressions;
using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <summary>A rule that would start, and what it would do, in order.</summary>
/// <param name="WritesToPerson">Whether the lead or the member gets email by it.</param>
public sealed record AutomationForecast(string Name, bool WritesToPerson, IReadOnlyList<AutomationForecastStep> Steps);

/// <param name="Do">email, sequence, task, tell or assign.</param>
/// <param name="What">The email's subject, the sequence's name, the task's title.</param>
/// <param name="Who">Whom it reaches; null for a task of whoever works the record by then.</param>
/// <param name="At">When it comes; null at once.</param>
/// <param name="Only">What is still to be decided by then: "if status is Signed"; null when nothing is.</param>
/// <param name="WhoId">The colleague it reaches, whom somebody else may share the name with; null for the lead or the member.</param>
/// <param name="NamesDay">
/// Of an email: false when it names neither a day nor a time. There is no placeholder for one (<see cref="MergeFields"/>), so only
/// its own words could. Null when there is a number or a weekday in them, which can stand for anything.
/// </param>
public sealed record AutomationForecastStep(string Do, string? What, string? Who, DateTime? At, string? Only, Guid? WhoId = null, bool? NamesDay = null);

/// <summary>What the rules would do, before anything happens.</summary>
/// <remarks>
/// Whether a rule starts is decided by the very check that starts it. Its steps are gone through as
/// a run goes through them, on the record as it would be, and one that would do nothing (nobody to
/// write to, an address that wants no email) is left out, as the run would skip it. What a branch
/// decides only later, after a wait, is named with its condition.
/// </remarks>
public sealed partial class AutomationEngine
{
    /// <summary>What all the rules of one event share.</summary>
    private sealed class Prospect
    {
        public required object Record { get; init; }
        public required AutomationTrigger? Trigger { get; init; }
        public required AutomationRecordView View { get; init; }
        public required IReadOnlyDictionary<string, FactValue> Facts { get; init; }
        public required SequenceTargetState Lead { get; init; }
        public required IReadOnlyDictionary<Guid, string> People { get; init; }
        public required string? Workspace { get; init; }
        public required TimeZoneInfo Zone { get; init; }

        /// <summary>Who works the record.</summary>
        public required Guid? Owner { get; set; }

        /// <summary>A rule gives the record to somebody, and the next rule finds it with them.</summary>
        public void Give(Guid owner)
        {
            Owner = owner;
            if (Record is Lead lead) lead.AssignedToUserId = owner;
            if (Record is Deal deal) deal.AssigneeId = owner;
        }

        public string? NameOf(Guid? person) => person is Guid id ? People.GetValueOrDefault(id) ?? "somebody" : null;
    }

    /// <summary>How far one rule has been followed.</summary>
    private sealed class Walk
    {
        public required AutomationRun Run { get; init; }
        public required SendWindow? Hours { get; init; }
        public required DateTime AtUtc { get; set; }

        /// <summary>Time will have passed.</summary>
        public required bool Later { get; set; }

        /// <summary>The rule itself has given the record to somebody.</summary>
        public bool Given { get; set; }

        /// <summary>Who works the record, or gets what nobody is named for; null when it may be anybody by then.</summary>
        public required Guid? Worker { get; set; }

        public bool Writes { get; set; }

        public List<AutomationForecastStep> Steps { get; } = [];

        public void WaitUntil(DateTime moment)
        {
            if (moment <= AtUtc) return;
            AtUtc = moment;
            Later = true;
            if (HasOwner(Run)) Worker = null;
        }
    }

    private static bool HasOwner(AutomationRun run) => (run.LeadId ?? run.DealId) != null;

    public async Task<IReadOnlyList<AutomationForecast>> ForecastAsync(string trigger, AutomationEvent evt, object record, DateTime? atUtc = null, CancellationToken ct = default)
    {
        if (evt.OrganizationId is not Guid organizationId) return [];
        var rules = await _rules.EnabledForTriggerAsync(organizationId, trigger, ct);
        if (rules.Count == 0) return [];

        var definition = AutomationCatalog.Find(trigger);
        var subject = SubjectOf(definition, evt) with { Unsaved = record };
        var view = await _records.ReadAsync(subject, ct);
        var lead = await LeadToWriteToAsync(evt, record, organizationId, ct);
        var people = (await _organizations.GetMembersAsync(organizationId, ct)).ToDictionary(m => m.UserId, m => m.User.Name);
        // Who works it is read as an action reads it (OwnerAsync).
        var worksIt = lead.Exists ? lead.OwnerUserId
            : (record as Deal ?? (evt.DealId is Guid deal ? await _deals.GetByIdAsync(deal, evt.ActorUserId, organizationId, ct) : null))?.AssigneeId;
        var prospect = new Prospect
        {
            Record = record,
            Trigger = definition,
            View = view,
            Facts = FactsOf(view, evt.Facts),
            Lead = lead,
            People = people,
            Workspace = (await _organizations.GetByIdAsync(organizationId, ct))?.Name,
            Zone = await _records.ZoneAsync(organizationId, ct),
            Owner = new[] { worksIt, evt.AssigneeId }.FirstOrDefault(id => id is Guid person && people.ContainsKey(person)),
        };
        var start = atUtc ?? Now();
        var starting = new List<AutomationForecast>();
        foreach (var rule in rules)
        {
            if (!await StartsAsync(rule, definition, evt, view, ct)) continue;
            var run = NewRun(rule, trigger, evt, subject, view.Name);
            var walk = new Walk
            {
                Run = run,
                Hours = SendWindows.Parse(rule.SendWindowJson),
                AtUtc = start,
                Later = atUtc != null,
                Worker = atUtc != null && HasOwner(run) ? null : prospect.Owner ?? run.ActorUserId,
            };
            await FollowAsync(prospect, walk, AutomationSteps.Parse(run.StepsJson), null, ct);
            if (walk.Steps.Count > 0) starting.Add(new AutomationForecast(run.RuleName, walk.Writes, walk.Steps));
        }
        return starting;
    }

    /// <summary>The lead these rules' emails go to, as it would be.</summary>
    private async Task<SequenceTargetState> LeadToWriteToAsync(AutomationEvent evt, object record, Guid organizationId, CancellationToken ct)
    {
        if (evt.LeadId is not Guid id) return SequenceTargetState.Missing;
        var saved = await _targets.TargetStateAsync("lead", id, organizationId, ct);
        return record is not Lead lead ? saved : saved with
        {
            Exists = true,
            Name = LeadKindRules.PersonOf(lead).Name ?? lead.Name,
            Email = LeadKindRules.EmailOf(lead),
            Status = lead.Status,
            OwnerUserId = lead.AssignedToUserId,
        };
    }

    /// <summary>Follows these steps; false when the run would stop at one of them.</summary>
    private async Task<bool> FollowAsync(Prospect prospect, Walk walk, IReadOnlyList<AutomationStep> steps, string? only, CancellationToken ct)
    {
        foreach (var step in steps)
        {
            var config = step.Config ?? new Dictionary<string, string>();
            var type = (step.Type ?? "").Trim();
            if (type == AutomationStepTypes.Wait)
            {
                if (EndOfWait(config, prospect.View, walk.AtUtc) is not DateTime end) return false;
                walk.WaitUntil(end);
            }
            else if (type == AutomationStepTypes.Branch && !walk.Later && !walk.Given)
            {
                var side = AutomationConditions.Holds(step.Condition, prospect.Facts) ? step.Then : step.Else;
                if (!await FollowAsync(prospect, walk, side ?? [], only, ct)) return false;
            }
            else if (type == AutomationStepTypes.Branch)
            {
                var said = AutomationConditions.Describe(step.Condition,
                    prospect.Trigger == null ? null : AutomationCatalog.WithFlex(prospect.Trigger, prospect.View.FlexFields, prospect.View.FlexDates));
                var before = (walk.AtUtc, walk.Later, walk.Worker);
                await FollowAsync(prospect, walk, step.Then ?? [], And(only, $"if {said}"), ct);
                var (after, worker) = (walk.AtUtc, walk.Worker);
                (walk.AtUtc, walk.Later, walk.Worker) = before;
                await FollowAsync(prospect, walk, step.Else ?? [], And(only, $"unless {said}"), ct);
                if (walk.Worker != worker) walk.Worker = null;
                walk.WaitUntil(after);
            }
            else
            {
                if (type == AutomationStepTypes.SendEmail) walk.WaitUntil(SendWindows.NextOpening(walk.Hours, prospect.Zone, walk.AtUtc));
                if (await ForeseeAsync(prospect, walk, type, config, only != null, ct) is not { } foreseen) continue;
                walk.Steps.Add(new AutomationForecastStep(foreseen.Do, foreseen.What, foreseen.Who ?? prospect.NameOf(foreseen.WhoId), walk.Later ? walk.AtUtc : null, only, foreseen.WhoId,
                    foreseen.Do == "email" && !MayNameDay().IsMatch($"{Value(config, "subject")} {Value(config, "body")}") ? false : null));
                walk.Writes |= foreseen.Writes;
            }
        }
        return true;
    }

    private static string And(string? first, string second) => first == null ? second : $"{first} and {second}";

    /// <summary>When a wait that begins at <paramref name="from"/> is over (WaitAsync); null when the record has no such date, which stops the run.</summary>
    private static DateTime? EndOfWait(IReadOnlyDictionary<string, string> config, AutomationRecordView view, DateTime from)
    {
        if (!string.Equals(Value(config, "mode"), "until", StringComparison.OrdinalIgnoreCase)) return from.Add(Span(Value(config, "amount"), Value(config, "unit")));
        return view.Dates.TryGetValue(Value(config, "date") ?? "", out var date) ? date.Add(Span(Value(config, "offsetAmount"), Value(config, "offsetUnit"))) : null;
    }

    /// <summary>What an action would do, and whether the person gets email by it; null when it would do nothing.</summary>
    private async Task<(string Do, string? What, string? Who, Guid? WhoId, bool Writes)?> ForeseeAsync(
        Prospect prospect, Walk walk, string type, IReadOnlyDictionary<string, string> config, bool perhaps, CancellationToken ct)
    {
        var run = walk.Run;
        Guid? Chosen(string key) => Guid.TryParse(Value(config, key), out var id) && prospect.People.ContainsKey(id) ? id : null;
        async Task<bool> RefusesAsync(string address, string? purpose) =>
            await _outbox.RefusalAsync(run.OrganizationId!.Value, [address], run.LeadId, null, purpose, prospect.View.MemberId, ct) != null;
        switch (type)
        {
            case AutomationStepTypes.CreateTask:
                var title = Value(config, "title");
                return ("task", string.IsNullOrWhiteSpace(title) ? "Follow up" : title.Trim(), null, Chosen("assigneeId") ?? walk.Worker, false);

            case AutomationStepTypes.Notify:
                return ("tell", null, null, Chosen("userId") ?? run.AssigneeId ?? run.ActorUserId, false);

            case AutomationStepTypes.Assign:
                if (Chosen("userId") is not Guid next || !HasOwner(run)) return null;
                if (!walk.Later && !perhaps) prospect.Give(next);
                walk.Given = true;
                walk.Worker = next;
                return ("assign", null, null, next, false);

            case AutomationStepTypes.SendEmail:
                var subject = Value(config, "subject");
                if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(Value(config, "body"))) return null;
                var (name, address, purpose) = IsClubRecord(run)
                    ? (prospect.View.MemberName, prospect.View.MemberEmail, PurposeOf(config))
                    : (prospect.Lead.Name, prospect.Lead.Email, null);
                if (string.IsNullOrWhiteSpace(address) || await RefusesAsync(address.Trim(), purpose)) return null;
                var values = MergeFields.For(name, address, prospect.Lead.CompanyName, prospect.NameOf(walk.Worker ?? prospect.Owner ?? run.ActorUserId), prospect.Workspace);
                return ("email", MergeFields.Fill(subject, values).Trim(), name, null, true);

            case AutomationStepTypes.AddToSequence:
                if (run.LeadId is not Guid lead || !Guid.TryParse(Value(config, "sequenceId"), out var sequenceId)
                    || (_modules != null && !await _modules.IsOnAsync(run.OrganizationId!.Value, WorkspaceModules.Sales, ct))
                    || await _targets.GetAsync(sequenceId, run.OrganizationId, ct) is not { } sequence
                    || await _targets.FindOpenEnrollmentAsync(sequence.Id, lead, ct) != null
                    || SequenceService.StopReason(prospect.Lead) != null
                    || (prospect.Lead.Email is { Length: > 0 } theirs && await RefusesAsync(theirs, null))) return null;
                return ("sequence", sequence.Name, prospect.Lead.Name, null,
                    !string.IsNullOrWhiteSpace(prospect.Lead.Email) && sequence.Steps.Any(s => string.Equals(s.Type.Trim(), "email", StringComparison.OrdinalIgnoreCase)));

            default:
                return null;
        }
    }

    /// <summary>What can say in the words of an email when something is: a number, a weekday, "tomorrow".</summary>
    [GeneratedRegex(@"\d|day\b|tomorrow|tonight|noon|di\b|dimanche|demain|soir|tag\b|mittwoch|morgen|heute", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MayNameDay();
}
