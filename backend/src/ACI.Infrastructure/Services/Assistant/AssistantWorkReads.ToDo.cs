using System.Globalization;
using System.Text.RegularExpressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantWorkReads
{
    private const string Tasks = "tasks", NextSteps = "next_steps", MeetingRequests = "meeting_requests", ContractsOut = "contracts_out", Sequences = "sequences", Nobody = "nobody";

    /// <summary>What narrows every one of these lists.</summary>
    /// <param name="Who">me, team, nobody, or a colleague's id, as asked or as this list takes it.</param>
    /// <param name="Whose">The person <paramref name="Who"/> is; null for the team, and for what nobody was given.</param>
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
        OnlyOf("status", query.Status, Tasks, ContractsOut);
        OnlyOf("priority", query.Priority, Tasks);
        OnlyOf("late", query.Late, Tasks);
        OnlyOf("calls", query.Calls, Tasks, NextSteps);
        OnlyOf("from", query.From, Tasks, MeetingRequests, ContractsOut);
        OnlyOf("to", query.To, Tasks, MeetingRequests, ContractsOut);
        asked.InOrder("from", query.From, "to", query.To);

        var who = MatchKeys.Fold(query.Who);
        if (who == "") who = what is Tasks or NextSteps && !asked.Words.Any && query.Record == null ? "me" : "team";
        var whose = who switch { "team" or Nobody => null, "me" => userId, _ => await ColleagueAsync(asked, who, organizationId, ct) };
        OnlyOf(Nobody, who == Nobody ? who : null, Tasks, NextSteps, MeetingRequests);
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
            NextSteps when query.Calls == true => await CallsAsync(asked, here, scope, ct),
            NextSteps => await NextStepsAsync(asked, here, scope, query.Calls, ct),
            MeetingRequests => await MeetingRequestsAsync(asked, here, scope, ct),
            Sequences => await SequencesAsync(asked, here, scope, ct),
            _ => await ContractsOutAsync(asked, here, scope, query, ct),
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
        if (scope.Who == Nobody) tasks = tasks.Where(t => t.AssigneeId == null);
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
            t.LeadId, Lead = t.Lead != null ? t.Lead.Name : null, LeadPhone = t.Lead != null ? t.Lead.ContactPersonPhone ?? t.Lead.Phone : null,
            t.DealId, Deal = t.Deal != null ? t.Deal.Name : null,
            // Whom a task on a deal is about is the deal's contact.
            ContactId = t.ContactId ?? (t.Deal != null ? t.Deal.ContactId : null),
            Contact = t.Contact != null ? t.Contact.Name : t.Deal != null && t.Deal.Contact != null ? t.Deal.Contact.Name : null,
            ContactPhone = t.Contact != null ? t.Contact.Phone : t.Deal != null && t.Deal.Contact != null ? t.Deal.Contact.Phone : null,
        }).ToListAsync(ct);
        // Of a task on no record only what made it knows whom it is about. Words are looked for in all of them, otherwise the page is enough.
        var alone = await _modules.IsOnAsync(scope.OrganizationId, WorkspaceModules.Club, ct) ? rows.Where(t => (t.LeadId ?? t.DealId ?? t.ContactId) == null).Select(t => t.Id).ToHashSet() : [];
        var members = await TaskMembers.OfAsync(_db, asked.Words.Any ? alone : [], scope.OrganizationId, ct);
        var found = rows.Where(t => (query.Calls == null || SaysToPhone(t.Title) == query.Calls) && asked.Words.AreIn(t.Title, t.Lead, t.Deal, t.Contact, members.GetValueOrDefault(t.Id).Name)).ToList();
        var inOrder = (status == completed
            ? found.OrderByDescending(t => t.CompletedAtUtc)
            : found.OrderBy(t => t.DueDateUtc ?? DateTime.MaxValue).ThenByDescending(t => t.Priority)).ThenBy(t => t.Id);
        var page = PageOf(asked, inOrder);
        if (!asked.Words.Any) members = await TaskMembers.OfAsync(_db, page.Select(t => t.Id).Where(alone.Contains), scope.OrganizationId, ct);
        var people = await PeopleAsync(page.Select(t => t.LeadId), page.Select(t => t.DealId), page.Select(t => t.ContactId), scope, here, ct);
        var words = await LastTalks.WordsAsync(_db, page.Where(t => SaysToPhone(t.Title)).Select(t => people.Talk(t.LeadId, t.DealId, t.ContactId)).OfType<LastTalk>(), scope.OrganizationId, here.Zone, ct);
        return PageOf(asked, scope, found, inOrder, t =>
        {
            var due = t.DueDateUtc is DateTime at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : (DateTime?)null;
            var about = new (string Kind, Guid? Id, string? Name)[] { (RecordTypes.Lead, t.LeadId, t.Lead), (RecordTypes.Deal, t.DealId, t.Deal), (RecordTypes.Contact, t.ContactId, t.Contact), (RecordTypes.Member, members.GetValueOrDefault(t.Id).Id, members.GetValueOrDefault(t.Id).Name) };
            var talk = people.Talk(t.LeadId, t.DealId, t.ContactId);
            var (ours, theirs) = words(SaysToPhone(t.Title) ? talk : null);
            return new AssistantTaskRow(
                t.Id, t.Title, t.Status switch { TaskStatus.InProgress => inProgress, TaskStatus.Completed => completed, TaskStatus.Cancelled => cancelled, _ => todo },
                t.Priority.ToString().ToLowerInvariant(), DueOf(due, here.Zone),
                due < today && !t.Completed && t.Status is TaskStatus.Todo or TaskStatus.InProgress, t.Assignee, t.Assignee == null ? t.Maker : null,
                about.Where(a => a.Name != null).Select(a => new AssistantRecordName(a.Kind, a.Id!.Value, a.Name!)).ToList(),
                new[] { t.LeadPhone, t.ContactPhone }.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)), talk?.In(here.Zone), ours, theirs, people.Stopped(t.LeadId, t.ContactId),
                t.Recurrence, here.DayOf(t.CreatedAtUtc), t.CompletedAtUtc is DateTime done ? here.DayOf(done) : null);
        }) with { State = status };
    }

    /// <summary>What was last had to do with the people of a page, and who of them asked not to be contacted.</summary>
    private sealed record People(IReadOnlyDictionary<Guid, LastTalk> Leads, IReadOnlyDictionary<Guid, LastTalk> Deals, IReadOnlyDictionary<Guid, LastTalk> Contacts, IReadOnlySet<Guid> Stops)
    {
        /// <summary>With whom something is about, which can be a lead, a deal and a contact at once; null when it is about nobody.</summary>
        public LastTalk? Talk(Guid? lead, Guid? deal, Guid? contact) =>
            lead == null && deal == null && contact == null ? null : LastTalk.None.And(Of(Leads, lead)).And(Of(Deals, deal)).And(Of(Contacts, contact));

        public bool Stopped(params Guid?[] ids) => ids.Any(id => id is Guid of && Stops.Contains(of));

        private static LastTalk? Of(IReadOnlyDictionary<Guid, LastTalk> talks, Guid? id) => id is Guid of ? talks.GetValueOrDefault(of) : null;
    }

    private async Task<People> PeopleAsync(IEnumerable<Guid?> leads, IEnumerable<Guid?> deals, IEnumerable<Guid?> contacts, Scope scope, Place here, CancellationToken ct)
    {
        static List<Guid> Ids(IEnumerable<Guid?> ids) => ids.OfType<Guid>().Distinct().ToList();
        var (ofLeads, ofDeals, ofContacts) = (Ids(leads), Ids(deals), Ids(contacts));
        return new(
            await LastTalks.OfLeadsAsync(_db, ofLeads, scope.UserId, scope.OrganizationId, here.Zone, ct),
            await LastTalks.OfDealsAsync(_db, ofDeals, scope.UserId, scope.OrganizationId, here.Zone, ct),
            await LastTalks.OfContactsAsync(_db, ofContacts, scope.UserId, scope.OrganizationId, here.Zone, ct),
            (await DoNotContactRules.LeadsAsync(_db, scope.OrganizationId, ofLeads, ct)).Union(await DoNotContactRules.ContactsAsync(_db, scope.OrganizationId, ofContacts, ct)).ToHashSet());
    }

    /// <summary>
    /// Whether a title says to phone somebody, in the three languages of the app. "Rappel" alone is a reminder, an "appel d'offres" a tender and an
    /// "appellation" a wine; and German puts the end of the word behind the name: "Ruf Frau Meier an".
    /// </summary>
    public static bool SaysToPhone(string title) => ToPhone().IsMatch(MatchKeys.Fold(title));

    [GeneratedRegex(@"\b(call(s|ing)?|phone|phoning|ring|tel|appel(s|er|ez|le)?(?!\s+d.offres?)|rappel(er|ez|le)|coup de fil|(an|ruck|zuruck)(zu)?ruf(e|en)?)\b|telephon|telefon|\bruf(e|en)?\b.{1,60}\b(an|zuruck)\b")]
    private static partial Regex ToPhone();

    /// <summary>
    /// The day, or the moment when somebody gave it a time. A day alone is kept as its midnight, here or in UTC, or as its last
    /// minute; and a task that a rule made is due so many days later to the second, which is no time to be anywhere.
    /// </summary>
    internal static string? DueOf(DateTime? due, TimeZoneInfo zone)
    {
        if (due is not DateTime at) return null;
        var time = TimeZoneInfo.ConvertTimeFromUtc(LookText.Utc(at), zone);
        return time is { Hour: < 3 } or { Hour: 23, Minute: 59 } || at.Ticks % TimeSpan.TicksPerMinute != 0
            ? $"{time:yyyy-MM-dd}" : at.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);
    }

    // ── What to do next for each lead ────────────────────────────────────────

    /// <summary>The leads of whoever was asked for. As My Work takes them: one given to nobody is the work of whoever made it.</summary>
    private IQueryable<Lead> LeadsOf(Scope scope)
    {
        var leads = _db.Leads.AsNoTracking().Where(l => l.OrganizationId == scope.OrganizationId);
        if (scope.Who == Nobody) leads = leads.Where(l => l.AssignedToUserId == null);
        return scope.Whose is Guid person ? leads.Where(WorkScope.LeadOf(person)) : leads;
    }

    /// <summary>The steps that are a call, as the tracker names them. Whom to phone is worked out from more than these (<see cref="CallsAsync"/>).</summary>
    private static readonly string[] CallSteps = ["start_outreach", "try_again"];

    private async Task<Result<object>> NextStepsAsync(Asked asked, Place here, Scope scope, bool? calls, CancellationToken ct)
    {
        var leads = LeadsOf(scope).Where(l => !l.IsConverted);
        if (scope.Record is { Id: var id }) leads = leads.Where(l => l.Id == id);

        var judged = await JudgedAsync(leads, here, scope.UserId, scope.OrganizationId, ct);
        var notBegun = judged.Where(l => l.Next?.Kind == ContractStand.FirstCall).ToList();
        var talks = await LastTalks.OfLeadsAsync(_db, notBegun.Select(l => l.Id).ToList(), scope.UserId, scope.OrganizationId, here.Zone, ct);
        foreach (var lead in notBegun) lead.Next = NextOf(lead, talks[lead.Id], here);

        static string Kind(LeadFacts lead) => lead.Next!.Kind.Replace('_', ' ');
        var found = judged
            .Where(l => l.Next != null && (calls == null || CallSteps.Contains(l.Next.Kind) == calls) && asked.Words.AreIn(l.Name, l.Company, l.Town, l.ContactPerson, Kind(l), l.Next.Action)).ToList();
        // Most of them often weigh the same. Then whoever still waits for an answer goes first, and after them the most promising.
        var inOrder = found.OrderByDescending(l => l.Next!.Priority).ThenBy(l => l.Waits ? l.CreatedAtUtc : DateTime.MaxValue).ThenByDescending(l => l.Score ?? int.MinValue)
            .ThenBy(l => MatchKeys.Fold(l.Name), StringComparer.Ordinal).ThenBy(l => l.Id);
        var people = await PeopleAsync(PageOf(asked, inOrder).Select(l => (Guid?)l.Id), [], [], scope, here, ct);
        return PageOf(asked, scope, found, inOrder, l => new AssistantNextStepRow(
            l.Id, l.Name, l.Company, l.Phone, l.Status, Kind(l), l.Next!.Action, l.Next.Because, l.Owner, l.Waits ? here.DaysSince(l.CreatedAtUtc) : null,
            people.Leads[l.Id].In(here.Zone), people.Stopped(l.Id))) with
        {
            GivenToNobody = found.Count(l => l.OwnerId == null),
            Groups = Grouped(asked, found, l => (null, Kind(l))).Groups,
        };
    }

    // ── Meetings asked for on the website, and contracts that are not signed yet ──

    private async Task<Result<object>> MeetingRequestsAsync(Asked asked, Place here, Scope scope, CancellationToken ct)
    {
        var leads = LeadsOf(scope);
        if (scope.Record is { Id: var id }) leads = leads.Where(l => l.Id == id);
        var requests = _db.MeetingBookings.AsNoTracking().Where(b => b.OrganizationId == scope.OrganizationId && b.Status == MeetingBookingStatuses.Requested);
        if (scope.From is DateTime start) requests = requests.Where(b => b.StartsAtUtc >= start);
        if (scope.Before is DateTime end) requests = requests.Where(b => b.StartsAtUtc < end);

        var rows = await requests.Join(leads, b => b.LeadId, l => l.Id, (b, l) => new
        {
            b.Id, b.LeadId, l.Name, l.Phone, l.ContactPersonPhone, l.Email, l.ContactPersonEmail, b.StartsAtUtc, b.DurationMinutes, b.MeetingType, b.Place, b.CreatedAtUtc,
            Owner = l.AssignedToUser != null ? l.AssignedToUser.Name : null,
        }).ToListAsync(ct);
        var found = rows.Where(b => asked.Words.AreIn(b.Name, b.Place)).ToList();
        var list = PageOf(asked, scope, found, found.OrderBy(b => b.StartsAtUtc).ThenBy(b => b.Id), b => new AssistantMeetingRequestRow(
            b.Id, b.LeadId, b.Name, Blank(b.ContactPersonPhone) ?? Blank(b.Phone), Blank(b.ContactPersonEmail) ?? Blank(b.Email),
            DateTime.SpecifyKind(b.StartsAtUtc, DateTimeKind.Utc), b.DurationMinutes, b.MeetingType?.Replace('_', ' '), b.Place, b.StartsAtUtc < here.Now,
            here.DayOf(b.CreatedAtUtc), here.DaysSince(b.CreatedAtUtc), b.Owner));
        return found.Count == 0 || await AnswersRequestsAsync(_db, scope.OrganizationId, ct) ? list : list with { AnsweredHere = false };
    }

    /// <summary>Whether a request for a meeting can be answered here at all: the website writes to the person, so a workspace that is not connected to one cannot.</summary>
    internal static async Task<bool> AnswersRequestsAsync(AppDbContext db, Guid organizationId, CancellationToken ct) =>
        MeetingBookingService.WebsiteOf(await db.OnboardingSettings.AsNoTracking().FirstOrDefaultAsync(s => s.OrganizationId == organizationId, ct)) != null;

    /// <summary>The contracts this person may see: one is as hidden as the private deal it belongs to.</summary>
    private IQueryable<Contract> ContractsIn(Guid userId, Guid organizationId)
    {
        var deals = _db.Deals.VisibleTo(_db, userId, organizationId);
        return _db.Contracts.AsNoTracking().Where(c => c.OrganizationId == organizationId && (c.DealId == null || deals.Any(d => d.Id == c.DealId)));
    }

    private async Task<Result<object>> ContractsOutAsync(Asked asked, Place here, Scope scope, AssistantToDoQuery query, CancellationToken ct)
    {
        const string open = "open", saidNo = "declined";
        var declined = asked.Word("status", query.Status, open, saidNo) == saidNo;
        string[] listed = declined ? [ContractStatuses.Declined] : [ContractStatuses.Sent, ContractStatuses.SignedByClient];
        if (asked.Refusal is { } refusal) return refusal;

        var deals = _db.Deals.VisibleTo(_db, scope.UserId, scope.OrganizationId);
        // Those that are over are read as well when somebody asks about one, to say what became of it. Drafts wait for nobody.
        var contracts = ContractsIn(scope.UserId, scope.OrganizationId);
        contracts = asked.Words.Any || scope.Record != null
            ? contracts.Where(c => c.Status != ContractStatuses.Draft)
            : contracts.Where(c => listed.Contains(c.Status));
        // Those they sent, and those of the people they look after, whoever sent them.
        if (scope.Whose is Guid person)
        {
            var (theirLeads, theirDeals) = (_db.Leads.Where(WorkScope.LeadOf(person)), deals.Where(WorkScope.DealOf(person)));
            contracts = contracts.Where(c => (c.SentByUserId ?? c.CreatedByUserId) == person || theirLeads.Any(l => l.Id == c.LeadId)
                || theirDeals.Any(d => d.Id == c.DealId || _db.Leads.Any(l => l.Id == c.LeadId && l.ConvertedToDealId == d.Id)));
        }
        if (scope.From is DateTime start) contracts = contracts.Where(c => c.SentAtUtc >= start);
        if (scope.Before is DateTime end) contracts = contracts.Where(c => c.SentAtUtc < end);
        if (scope.Record is { Id: var id } record)
            // A deal's are also those of the lead it came from, as on its page.
            contracts = record.Kind == RecordTypes.Lead
                ? contracts.Where(c => c.LeadId == id)
                : contracts.Where(c => c.DealId == id || (c.DealId == null && _db.Leads.Any(l => l.Id == c.LeadId && l.ConvertedToDealId == id)));

        var rows = await contracts.Select(c => new
        {
            c.Id, c.Title, c.CounterpartyName, c.Status, c.SentAtUtc, c.FirstViewedAtUtc, c.LeadId, c.DealId, HasReason = c.ClosedReason != null,
            SentBy = _db.Users.Where(u => u.Id == (c.SentByUserId ?? c.CreatedByUserId)).Select(u => u.Name).FirstOrDefault(),
            Since = (c.Status == ContractStatuses.Sent ? c.SentAtUtc : c.Status == ContractStatuses.SignedByClient ? c.ClientSignedAtUtc : c.Status == ContractStatuses.Countersigned ? c.CounterSignedAtUtc : c.UpdatedAtUtc) ?? c.UpdatedAtUtc,
            For = deals.Where(d => d.Id == (c.DealId ?? _db.Leads.Where(l => l.Id == c.LeadId).Select(l => l.ConvertedToDealId).FirstOrDefault()))
                .Select(d => new { d.Amount, d.Currency, Owner = d.Assignee != null ? d.Assignee.Name : null }).FirstOrDefault(),
            Lead = _db.Leads.Where(l => l.Id == c.LeadId).Select(l => new { l.Phone, l.ContactPersonPhone, Owner = l.AssignedToUser != null ? l.AssignedToUser.Name : null }).FirstOrDefault(),
            Contact = deals.Where(d => d.Id == c.DealId && d.Contact != null).Select(d => new { d.ContactId, d.Contact!.Phone }).FirstOrDefault(),
        }).ToListAsync(ct);
        var found = rows.Where(c => listed.Contains(c.Status) && asked.Words.AreIn(c.Title, c.CounterpartyName)).ToList();
        var (byTracker, tracked) = await ByTheTrackerAsync(asked, here, scope, declined, ct);
        var note = asked.Words.Left(found.Count + tracked);
        var others = rows.Where(c => !listed.Contains(c.Status) && asked.Words.AreIn(c.Title, c.CounterpartyName)).OrderByDescending(c => c.Since).ToList();
        // First those that wait for us. Of the declined ones the last is asked for.
        var inOrder = found.OrderBy(c => c.Status == ContractStatuses.Sent).ThenByDescending(c => c.Status == ContractStatuses.Declined ? c.Since : default).ThenBy(c => c.Since).ThenBy(c => c.Id);
        var page = PageOf(asked, inOrder);
        var people = await PeopleAsync(page.Select(c => c.LeadId), page.Select(c => c.DealId), page.Select(c => c.Contact?.ContactId), scope, here, ct);
        var words = await LastTalks.WordsAsync(_db, page.Select(c => people.Talk(c.LeadId, c.DealId, c.Contact?.ContactId)).OfType<LastTalk>(), scope.OrganizationId, here.Zone, ct);
        return PageOf(asked, scope, found, inOrder, c =>
        {
            var talk = people.Talk(c.LeadId, c.DealId, c.Contact?.ContactId);
            var (ours, theirs) = words(talk);
            var ended = c.Status == ContractStatuses.Declined;
            return new AssistantContractRow(
                c.Id, c.Title, c.CounterpartyName, Blank(c.Lead?.ContactPersonPhone) ?? Blank(c.Lead?.Phone) ?? Blank(c.Contact?.Phone), ended ? null : c.Status == ContractStatuses.Sent ? "them" : "us",
                ended ? null : here.DayOf(c.Since), ended ? null : here.DaysSince(c.Since), ended ? here.DayOf(c.Since) : null, ended && c.HasReason,
                c.SentAtUtc is DateTime sent ? here.DayOf(sent) : null, c.FirstViewedAtUtc is DateTime opened ? here.DayOf(opened) : null, c.SentBy, talk?.In(here.Zone), ours, theirs, people.Stopped(c.LeadId, c.Contact?.ContactId),
                c.For?.Amount, c.For?.Amount == null ? null : here.CurrencyOf(c.For.Currency), c.LeadId, c.DealId, c.Lead?.Owner ?? c.For?.Owner);
        }) with
        {
            Note = note,
            NotListed = LookText.Join("; ", [.. others.Take(5).Select(c => $"{c.CounterpartyName}: {LookText.Words(c.Status)!.ToLowerInvariant()} on {here.DayOf(c.Since):yyyy-MM-dd}{(c.HasReason ? ", a reason is written on the contract in CadenceE" : "")}"),
                others.Count > 5 ? $"{others.Count - 5} more" : null]),
            ByTracker = tracked == 0 ? null : byTracker,
            MoreByTracker = tracked > byTracker.Count ? tracked - byTracker.Count : null,
        };
    }

    private const int NamedByTracker = 10;

    /// <summary>
    /// Who has our contract by the tracker of their lead alone or, for the declined, did not sign it. None went out to them from
    /// here, so a list of contracts would keep quiet about them. Whoever is asked for by name is told with either list.
    /// </summary>
    private async Task<(IReadOnlyList<AssistantTrackerRow> Named, int Count)> ByTheTrackerAsync(Asked asked, Place here, Scope scope, bool declined, CancellationToken ct)
    {
        var deals = _db.Deals.AsNoTracking().VisibleTo(_db, scope.UserId, scope.OrganizationId);
        var leads = _db.Leads.AsNoTracking().Where(l => l.OrganizationId == scope.OrganizationId && l.PipelineState != null && l.PipelineState.Contains("contractS"));
        if (scope.Whose is Guid person)
        {
            var (theirLeads, theirDeals) = (_db.Leads.Where(WorkScope.LeadOf(person)), deals.Where(WorkScope.DealOf(person)));
            leads = leads.Where(l => theirLeads.Any(t => t.Id == l.Id) || theirDeals.Any(d => d.Id == l.ConvertedToDealId));
        }
        if (scope.Record is { Id: var id } record) leads = record.Kind == RecordTypes.Lead ? leads.Where(l => l.Id == id) : leads.Where(l => l.ConvertedToDealId == id);

        var either = asked.Words.Any || scope.Record != null;
        var tracked = (await JudgedAsync(leads, here, scope.UserId, scope.OrganizationId, ct))
            // One that did go out from here is in the list itself, and says more than the tracker. One that was withdrawn here is in neither.
            .Where(l => l.Contract is null or { ByTracker: true } or { Status: ContractStatuses.Voided })
            .Select(l => (Lead: l, NotSigned: LeadTracker.NotSigned(l.PipelineState, out var sent), Sent: sent))
            .Where(t => (t.NotSigned || (t.Lead.State != "lost" && t.Lead.Contract is { WaitsForThem: true })) && (either || t.NotSigned == declined)
                // Without a day nobody knows whether it was in these days, which is said.
                && !(t.Sent is DateOnly day && (here.Start(day) < scope.From || here.Start(day) >= scope.Before))).ToList();

        // A lead that became a deal counts for as long as that is open, and one who did not sign also once it is lost.
        var dealIds = tracked.Select(t => t.Lead.DealId).OfType<Guid>().ToList();
        var became = await deals.Where(d => dealIds.Contains(d.Id) && !_db.Contracts.Any(c => c.DealId == d.Id && c.Status != ContractStatuses.Draft)).Select(d => new
        {
            d.Id, Owner = d.Assignee != null ? d.Assignee.Name : null,
            Won = d.IsWon ?? (d.DealStage != null && d.DealStage.IsWon ? true : d.DealStage != null && d.DealStage.IsLost ? false : null),
        }).ToDictionaryAsync(d => d.Id, ct);
        var found = tracked.Where(t => (!t.Lead.IsConverted || (t.Lead.DealId is Guid id && became.GetValueOrDefault(id) is { } deal && (deal.Won == null || (deal.Won == false && t.NotSigned))))
            && asked.Words.AreIn(t.Lead.Name, t.Lead.Company, t.Lead.ContactPerson)).ToList();
        if (found.Count == 0) return ([], 0);

        // Whoever has had it longest first, and of those who did not sign the last ones.
        var named = found.OrderBy(t => t.NotSigned != declined).ThenBy(t => t.NotSigned ? -(t.Sent?.DayNumber ?? 0) : t.Sent?.DayNumber ?? int.MaxValue).ThenBy(t => t.Lead.Id).Take(NamedByTracker).ToList();
        var stopped = await StoppedAsync(named.Select(t => t.Lead), scope.OrganizationId, ct);
        var (leadIds, theirs) = (named.Select(t => (Guid?)t.Lead.Id).ToList(), named.Select(t => t.Lead.DealId).Where(d => d != null).ToList());
        var drafts = await ContractsIn(scope.UserId, scope.OrganizationId).Where(c => c.Status == ContractStatuses.Draft && (leadIds.Contains(c.LeadId) || theirs.Contains(c.DealId)))
            .Select(c => new { c.LeadId, c.DealId }).ToListAsync(ct);
        return (named.Select(t =>
        {
            var (lead, since) = (t.Lead, t.NotSigned ? null : t.Sent);
            return new AssistantTrackerRow(
                lead.Id, lead.Name, Blank(lead.Phone), lead.Owner ?? (lead.DealId is Guid id ? became.GetValueOrDefault(id)?.Owner : null),
                since, since is DateOnly day && here.DaysSince(here.Start(day)) is >= 0 and var days ? days : null,
                stopped.Contains(lead.Id), drafts.Exists(d => d.LeadId == lead.Id || (d.DealId != null && d.DealId == lead.DealId)), t.NotSigned ? ContractStand.NotSigned(t.Sent) : lead.Contract!.In(here.Zone));
        }).ToList(), found.Count);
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
        var found = rows.Where(e => asked.Words.AreIn(e.TargetName, e.Name)).ToList();
        return PageOf(asked, scope, found, found.OrderByDescending(e => e.GoesOut).ThenBy(e => e.NextActionAtUtc).ThenBy(e => e.Id), e => new AssistantSequenceRow(
            e.Id, e.Name, new AssistantRecordName(e.TargetType, e.TargetId, e.TargetName), e.Status, Math.Min(e.CurrentStep + 1, e.Steps), e.Steps,
            e.GoesOut && e.NextActionAtUtc is DateTime next ? here.DayOf(next) : null, e.StartedBy));
    }
}
