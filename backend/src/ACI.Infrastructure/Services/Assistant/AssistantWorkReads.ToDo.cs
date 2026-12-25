using System.Globalization;
using System.Text.RegularExpressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantWorkReads
{
    private const string Tasks = "tasks", NextSteps = "next_steps", MeetingRequests = "meeting_requests", ContractsOut = "contracts_out", Sequences = "sequences";

    /// <summary>What narrows every one of these lists.</summary>
    /// <param name="Who">me, team, or a colleague's id, as asked or as this list takes it.</param>
    /// <param name="Whose">The person <paramref name="Who"/> is; null for the team.</param>
    private sealed record Scope(Guid UserId, Guid OrganizationId, string Who, Guid? Whose, AssistantRecordRef? Record, DateTime? From, DateTime? Before);

    public async Task<Result<object>> ToDoAsync(Guid userId, Guid organizationId, AssistantToDoQuery query, CancellationToken ct = default)
    {
        var asked = new Asked(query);
        string[] lists = [Tasks, NextSteps, MeetingRequests, ContractsOut, Sequences];
        if (asked.Word("list", query.What, lists) is not { } what) return asked.Refusal ?? DomainErrors.AssistantDoor.UnknownChoice("list", "", lists);
        if (what != Tasks && !await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct)) return DomainErrors.Modules.Off(WorkspaceModules.Sales);

        // Left out without a word, a filter that a list does not have would make the answer look like another one.
        void OnlyOf(string filter, object? given, params string[] having)
        {
            if (given != null && !having.Contains(what)) asked.Refuse(DomainErrors.AssistantDoor.Unanswerable($"\"{filter}\" is only for {string.Join(", ", having)}."));
        }
        OnlyOf("status", query.Status, Tasks);
        OnlyOf("priority", query.Priority, Tasks);
        OnlyOf("late", query.Late, Tasks);
        OnlyOf("calls", query.Calls, Tasks, NextSteps);
        OnlyOf("from", query.From, Tasks, MeetingRequests, ContractsOut);
        OnlyOf("to", query.To, Tasks, MeetingRequests, ContractsOut);
        asked.InOrder("from", query.From, "to", query.To);

        var who = MatchKeys.Fold(query.Who);
        if (who == "") who = what is Tasks or NextSteps && !asked.Words.Any && query.Record == null ? "me" : "team";
        var whose = who switch { "team" => null, "me" => userId, _ => await ColleagueAsync(asked, who, organizationId, ct) };
        if (query.Record is { } record)
        {
            string[] kinds = what switch
            {
                Tasks => [RecordTypes.Lead, RecordTypes.Deal, RecordTypes.Contact, RecordTypes.Company],
                ContractsOut => [RecordTypes.Lead, RecordTypes.Deal],
                Sequences => [RecordTypes.Lead, RecordTypes.Contact],
                _ => [RecordTypes.Lead],
            };
            if (!kinds.Contains(record.Kind)) asked.Refuse(DomainErrors.AssistantDoor.UnknownChoice("kind", record.Kind ?? "", kinds));
            else if (!await _records.ExistsAsync(record.Kind!, record.Id, userId, organizationId, ct)) asked.Refuse(DomainErrors.AssistantDoor.NoSuchRecord);
        }
        if (asked.Refusal is { } refusal) return refusal;

        var here = await PlaceAsync(organizationId, ct);
        var scope = new Scope(userId, organizationId, who, whose, query.Record,
            query.From is DateOnly from ? here.Start(from) : null, query.To is DateOnly to ? here.Start(to.AddDays(1)) : null);
        return what switch
        {
            Tasks => await TasksAsync(asked, here, scope, query, ct),
            NextSteps => await NextStepsAsync(asked, here, scope, query.Calls, ct),
            MeetingRequests => await MeetingRequestsAsync(asked, here, scope, ct),
            Sequences => await SequencesAsync(asked, here, scope, ct),
            _ => await ContractsOutAsync(asked, here, scope, ct),
        };
    }

    /// <summary>The page that was asked for, of rows in their order.</summary>
    private static AssistantWorkList<TRow> PageOf<T, TRow>(Asked asked, Scope scope, IReadOnlyCollection<T> found, IEnumerable<T> inOrder, Func<T, TRow> row) =>
        new(found.Count, asked.Page, PageOf(asked, inOrder).Select(row).ToList()) { Who = scope.Who, Note = asked.Words.Left(found.Count) };

    private static List<T> PageOf<T>(Asked asked, IEnumerable<T> inOrder) => inOrder.Skip((asked.Page - 1) * asked.Take).Take(asked.Take).ToList();

    // ── Tasks ────────────────────────────────────────────────────────────────

    private async Task<Result<object>> TasksAsync(Asked asked, Place here, Scope scope, AssistantToDoQuery query, CancellationToken ct)
    {
        const string open = "open", todo = "todo", inProgress = "in_progress", completed = "completed", cancelled = "cancelled", all = "all";
        var status = asked.Word("status", query.Status, open, todo, inProgress, completed, cancelled, all) ?? open;
        var priority = asked.Word("priority", query.Priority, [.. Enum.GetNames<TaskPriority>().Select(p => p.ToLowerInvariant())]);
        if (query.Late != null && status is completed or cancelled or all)
            asked.Refuse(DomainErrors.AssistantDoor.Unanswerable("Only open tasks can be late. Leave the status out."));
        if (asked.Refusal is { } refusal) return refusal;

        // As the morning brief says it: late once its whole day has passed.
        var today = here.Start(here.DayOf(here.Now));
        var tasks = _db.TaskItems.AsNoTracking().VisibleTo(_db, scope.UserId, scope.OrganizationId);
        if (scope.Whose is Guid person) tasks = tasks.Where(WorkScope.TaskOf(person));
        tasks = status switch
        {
            open => tasks.Where(t => !t.Completed && t.Status != TaskStatus.Completed && t.Status != TaskStatus.Cancelled),
            todo => tasks.Where(t => t.Status == TaskStatus.Todo),
            inProgress => tasks.Where(t => t.Status == TaskStatus.InProgress),
            completed => tasks.Where(t => t.Status == TaskStatus.Completed),
            cancelled => tasks.Where(t => t.Status == TaskStatus.Cancelled),
            _ => tasks,
        };
        if (priority != null) { var level = Enum.Parse<TaskPriority>(priority, ignoreCase: true); tasks = tasks.Where(t => t.Priority == level); }
        if (query.Late is bool late) tasks = tasks.Where(t => (t.DueDateUtc != null && t.DueDateUtc < today) == late);
        if (scope.From is DateTime start) tasks = status == completed ? tasks.Where(t => t.CompletedAtUtc >= start) : tasks.Where(t => t.DueDateUtc >= start);
        if (scope.Before is DateTime end) tasks = status == completed ? tasks.Where(t => t.CompletedAtUtc < end) : tasks.Where(t => t.DueDateUtc < end);
        if (scope.Record is { Id: var id } record)
            tasks = record.Kind switch
            {
                RecordTypes.Lead => tasks.Where(t => t.LeadId == id),
                RecordTypes.Deal => tasks.Where(t => t.DealId == id),
                RecordTypes.Contact => tasks.Where(t => t.ContactId == id),
                _ => tasks.Where(t => t.Lead!.CompanyId == id || t.Deal!.CompanyId == id || t.Contact!.CompanyId == id),
            };

        var rows = await tasks.Select(t => new
        {
            t.Id, t.Title, t.Status, t.Completed, t.Priority, t.DueDateUtc, t.Recurrence, t.CreatedAtUtc, t.CompletedAtUtc,
            Assignee = t.Assignee != null ? t.Assignee.Name : null, Maker = t.User.Name,
            t.LeadId, Lead = t.Lead != null ? t.Lead.Name : null, LeadPhone = t.Lead != null ? t.Lead.ContactPersonPhone ?? t.Lead.Phone : null, LeadSpoken = t.Lead != null ? t.Lead.LastContactedAt : null,
            t.DealId, Deal = t.Deal != null ? t.Deal.Name : null,
            // Whom a task on a deal is about is the deal's contact.
            ContactId = t.ContactId ?? (t.Deal != null ? t.Deal.ContactId : null),
            Contact = t.Contact != null ? t.Contact.Name : t.Deal != null && t.Deal.Contact != null ? t.Deal.Contact.Name : null,
            ContactPhone = t.Contact != null ? t.Contact.Phone : t.Deal != null && t.Deal.Contact != null ? t.Deal.Contact.Phone : null,
        }).ToListAsync(ct);
        var found = rows.Where(t => (query.Calls == null || SaysToPhone(t.Title) == query.Calls) && asked.Words.AreIn(t.Title, t.Lead, t.Deal, t.Contact, t.Assignee)).ToList();
        var inOrder = (status == completed
            ? found.OrderByDescending(t => t.CompletedAtUtc)
            : found.OrderBy(t => t.DueDateUtc ?? DateTime.MaxValue).ThenByDescending(t => t.Priority)).ThenBy(t => t.Id);
        var page = PageOf(asked, inOrder);
        var onDeals = await LastTalks.OfDealsAsync(_db, page.Where(t => t.DealId != null).Select(t => t.DealId!.Value).Distinct().ToList(), scope.UserId, scope.OrganizationId, ct);
        var withContacts = await LastTalks.OfContactsAsync(_db, page.Where(t => t.ContactId != null).Select(t => t.ContactId!.Value).Distinct().ToList(), scope.UserId, scope.OrganizationId, ct);
        return PageOf(asked, scope, found, inOrder, t =>
        {
            var due = t.DueDateUtc is DateTime at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : (DateTime?)null;
            var about = new (string Kind, Guid? Id, string? Name)[] { (RecordTypes.Lead, t.LeadId, t.Lead), (RecordTypes.Deal, t.DealId, t.Deal), (RecordTypes.Contact, t.ContactId, t.Contact) };
            var spoken = new[] { t.LeadSpoken, Spoken(onDeals, t.DealId), Spoken(withContacts, t.ContactId) }.Max();
            return new AssistantTaskRow(
                t.Id, t.Title, t.Status switch { TaskStatus.InProgress => inProgress, TaskStatus.Completed => completed, TaskStatus.Cancelled => cancelled, _ => todo },
                t.Priority.ToString().ToLowerInvariant(), DueOf(due, here),
                due < today && !t.Completed && t.Status is TaskStatus.Todo or TaskStatus.InProgress, t.Assignee, t.Assignee == null ? t.Maker : null,
                about.Where(a => a.Name != null).Select(a => new AssistantRecordName(a.Kind, a.Id!.Value, a.Name!)).ToList(),
                new[] { t.LeadPhone, t.ContactPhone }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)), spoken is DateTime last ? here.DayOf(last) : null, t.Recurrence, here.DayOf(t.CreatedAtUtc), t.CompletedAtUtc is DateTime done ? here.DayOf(done) : null);
        }) with { State = status };

        static DateTime? Spoken(IReadOnlyDictionary<Guid, DateTime> last, Guid? id) => id is Guid of && last.TryGetValue(of, out var at) ? at : null;
    }

    /// <summary>Whether a title says to phone somebody, in the three languages of the app. "Rappel" alone is a reminder, and an "appellation" is a wine.</summary>
    public static bool SaysToPhone(string title) => ToPhone().IsMatch(MatchKeys.Fold(title));

    [GeneratedRegex(@"\b(call(s|ing)?|phone|phoning|ring|tel|appel(s|er|ez|le)?|rappel(er|ez|le)|coup de fil|(an|ruck|zuruck)(zu)?ruf(e|en)?)\b|telephon|telefon")]
    private static partial Regex ToPhone();

    /// <summary>
    /// The day, or the moment when somebody gave it a time. A day alone is kept as its midnight, here or in UTC, or as its last
    /// minute; and a task that a rule made is due so many days later to the second, which is no time to be anywhere.
    /// </summary>
    private static string? DueOf(DateTime? due, Place here)
    {
        if (due is not DateTime at) return null;
        var time = TimeZoneInfo.ConvertTimeFromUtc(at, here.Zone);
        return time is { Hour: < 3 } or { Hour: 23, Minute: 59 } || at.Ticks % TimeSpan.TicksPerMinute != 0
            ? $"{time:yyyy-MM-dd}" : at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    // ── What to do next for each lead ────────────────────────────────────────

    /// <summary>The steps that are a call, as the tracker names them.</summary>
    private static readonly string[] CallSteps = ["start_outreach", "try_again"];

    private async Task<Result<object>> NextStepsAsync(Asked asked, Place here, Scope scope, bool? calls, CancellationToken ct)
    {
        // As My Work takes them: a lead given to nobody is the work of whoever made it.
        var leads = _db.Leads.AsNoTracking().Where(l => l.OrganizationId == scope.OrganizationId && !l.IsConverted);
        if (scope.Whose is Guid person) leads = leads.Where(WorkScope.LeadOf(person));
        if (scope.Record is { Id: var id }) leads = leads.Where(l => l.Id == id);

        static string Kind(LeadFacts lead) => lead.Next!.Kind.Replace('_', ' ');
        var found = (await JudgedAsync(leads, here, ct))
            .Where(l => l.Next != null && (calls == null || CallSteps.Contains(l.Next.Kind) == calls) && asked.Words.AreIn(l.Name, l.Company, l.Town, l.ContactPerson, l.Owner, Kind(l), l.Next.Action)).ToList();
        // Most of them often weigh the same. Then whoever still waits for an answer goes first, and after them the most promising.
        var inOrder = found.OrderByDescending(l => l.Next!.Priority).ThenBy(l => l.Waits ? l.CreatedAtUtc : DateTime.MaxValue).ThenByDescending(l => l.Score ?? int.MinValue)
            .ThenBy(l => MatchKeys.Fold(l.Name), StringComparer.Ordinal).ThenBy(l => l.Id);
        var stopped = await StoppedAsync(PageOf(asked, inOrder), scope.OrganizationId, ct);
        return PageOf(asked, scope, found, inOrder, l => new AssistantNextStepRow(
            l.Id, l.Name, l.Company, l.Phone, l.Status, Kind(l), l.Next!.Action, l.Next.Because, l.Owner, l.Waits ? here.DaysSince(l.CreatedAtUtc) : null,
            l.LastContactedAt is DateTime at ? here.DayOf(at) : null, stopped.Contains(l.Id))) with
        {
            GivenToNobody = found.Count(l => l.OwnerId == null),
            Groups = Grouped(asked, found, l => (null, Kind(l))).Groups,
        };
    }

    // ── Meetings asked for on the website, and contracts that are not signed yet ──

    private async Task<Result<object>> MeetingRequestsAsync(Asked asked, Place here, Scope scope, CancellationToken ct)
    {
        var leads = _db.Leads.AsNoTracking().Where(l => l.OrganizationId == scope.OrganizationId);
        if (scope.Whose is Guid person) leads = leads.Where(WorkScope.LeadOf(person));
        if (scope.Record is { Id: var id }) leads = leads.Where(l => l.Id == id);
        var requests = _db.MeetingBookings.AsNoTracking().Where(b => b.OrganizationId == scope.OrganizationId && b.Status == MeetingBookingStatuses.Requested);
        if (scope.From is DateTime start) requests = requests.Where(b => b.StartsAtUtc >= start);
        if (scope.Before is DateTime end) requests = requests.Where(b => b.StartsAtUtc < end);

        var rows = await requests.Join(leads, b => b.LeadId, l => l.Id, (b, l) => new
        {
            b.Id, b.LeadId, l.Name, b.StartsAtUtc, b.DurationMinutes, b.MeetingType, b.Place, b.CreatedAtUtc, Owner = l.AssignedToUser != null ? l.AssignedToUser.Name : null,
        }).ToListAsync(ct);
        var found = rows.Where(b => asked.Words.AreIn(b.Name, b.Place, b.Owner)).ToList();
        return PageOf(asked, scope, found, found.OrderBy(b => b.StartsAtUtc).ThenBy(b => b.Id), b => new AssistantMeetingRequestRow(
            b.Id, b.LeadId, b.Name, DateTime.SpecifyKind(b.StartsAtUtc, DateTimeKind.Utc), b.DurationMinutes, b.MeetingType?.Replace('_', ' '), b.Place, b.StartsAtUtc < here.Now,
            here.DayOf(b.CreatedAtUtc), here.DaysSince(b.CreatedAtUtc), b.Owner));
    }

    private async Task<Result<object>> ContractsOutAsync(Asked asked, Place here, Scope scope, CancellationToken ct)
    {
        var deals = _db.Deals.VisibleTo(_db, scope.UserId, scope.OrganizationId);
        var contracts = _db.Contracts.AsNoTracking().Where(c => c.OrganizationId == scope.OrganizationId
            && (c.Status == ContractStatuses.Sent || c.Status == ContractStatuses.SignedByClient)
            && (c.DealId == null || deals.Any(d => d.Id == c.DealId)));
        if (scope.Whose is Guid person) contracts = contracts.Where(c => (c.SentByUserId ?? c.CreatedByUserId) == person);
        if (scope.From is DateTime start) contracts = contracts.Where(c => c.SentAtUtc >= start);
        if (scope.Before is DateTime end) contracts = contracts.Where(c => c.SentAtUtc < end);
        if (scope.Record is { Id: var id } record)
            // A deal's are also those of the lead it came from, as on its page.
            contracts = record.Kind == RecordTypes.Lead
                ? contracts.Where(c => c.LeadId == id)
                : contracts.Where(c => c.DealId == id || (c.DealId == null && _db.Leads.Any(l => l.Id == c.LeadId && l.ConvertedToDealId == id)));

        var rows = await contracts.Select(c => new
        {
            c.Id, c.Title, c.CounterpartyName, c.Status, c.SentAtUtc, c.ClientSignedAtUtc, c.LeadId, c.DealId,
            SentBy = _db.Users.Where(u => u.Id == (c.SentByUserId ?? c.CreatedByUserId)).Select(u => u.Name).FirstOrDefault(),
            Since = (c.Status == ContractStatuses.SignedByClient ? c.ClientSignedAtUtc : c.SentAtUtc) ?? c.UpdatedAtUtc,
            For = deals.Where(d => d.Id == (c.DealId ?? _db.Leads.Where(l => l.Id == c.LeadId).Select(l => l.ConvertedToDealId).FirstOrDefault())).Select(d => new { d.Amount, d.Currency }).FirstOrDefault(),
        }).ToListAsync(ct);
        var found = rows.Where(c => asked.Words.AreIn(c.Title, c.CounterpartyName, c.SentBy)).ToList();
        string CurrencyOf(string? currency) => string.IsNullOrWhiteSpace(currency) ? here.Currency : currency.Trim().ToUpperInvariant();
        // First those that wait for us.
        return PageOf(asked, scope, found, found.OrderBy(c => c.Status == ContractStatuses.Sent).ThenBy(c => c.Since).ThenBy(c => c.Id), c => new AssistantContractRow(
            c.Id, c.Title, c.CounterpartyName, c.Status == ContractStatuses.Sent ? "them" : "us", here.DayOf(c.Since), here.DaysSince(c.Since),
            c.SentAtUtc is DateTime sent ? here.DayOf(sent) : null, c.SentBy, c.For?.Amount, c.For?.Amount == null ? null : CurrencyOf(c.For.Currency), c.LeadId, c.DealId));
    }

    // ── Whom a sequence of prepared emails still writes to ───────────────────

    private async Task<Result<object>> SequencesAsync(Asked asked, Place here, Scope scope, CancellationToken ct)
    {
        const string active = "active", paused = "paused";
        var people = _db.OutreachEnrollments.AsNoTracking().Where(e => e.OrganizationId == scope.OrganizationId && (e.Status == active || e.Status == paused));
        if (scope.Whose is Guid person) people = people.Where(e => e.EnrolledByUserId == person);
        if (scope.Record is { Id: var id, Kind: var kind }) people = people.Where(e => e.TargetType == kind && e.TargetId == id);

        var rows = await people.Join(_db.OutreachSequences, e => e.SequenceId, s => s.Id, (e, s) => new
        {
            e.Id, e.TargetType, e.TargetId, e.TargetName, e.Status, e.CurrentStep, e.NextActionAtUtc, s.Name, Steps = s.Steps.Count, GoesOut = e.Status == active && s.Status == active,
            StartedBy = _db.Users.Where(u => u.Id == e.EnrolledByUserId).Select(u => u.Name).FirstOrDefault(),
        }).ToListAsync(ct);
        var found = rows.Where(e => asked.Words.AreIn(e.TargetName, e.Name, e.StartedBy)).ToList();
        return PageOf(asked, scope, found, found.OrderByDescending(e => e.GoesOut).ThenBy(e => e.NextActionAtUtc).ThenBy(e => e.Id), e => new AssistantSequenceRow(
            e.Id, e.Name, new AssistantRecordName(e.TargetType, e.TargetId, e.TargetName), e.Status, Math.Min(e.CurrentStep + 1, e.Steps), e.Steps,
            e.GoesOut && e.NextActionAtUtc is DateTime next ? here.DayOf(next) : null, e.StartedBy));
    }
}
