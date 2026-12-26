using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantRecords"/>
/// <remarks>
/// <para>
/// The record itself comes from the service its page uses, so whoever may not open the page gets
/// nothing here; what hangs on it is read with one query for each table, each naming the
/// workspace and each leaving out other people's private deals (<see cref="DealVisibility"/>).
/// </para>
/// <para>
/// Reading takes no permission in the app, so what is closed to Claude has to be left out here: a
/// task's description and notes (a rule writes there why a member is at risk or what they owe), a
/// contract's text, signatures and amounts, and of a member the dues, balance, notes, household and how to reach them.
/// </para>
/// </remarks>
public sealed partial class AssistantRecords : IAssistantRecords
{
    private readonly AppDbContext _db;
    private readonly IWorkspaceModules _modules;
    private readonly IAssistantWorkspace _workspace;
    private readonly ILeadService _leads;
    private readonly IDealService _deals;
    private readonly IDealLineItemService _lines;
    private readonly IContactService _contacts;
    private readonly IContactRelationshipService _relationships;
    private readonly ICompanyService _companies;
    private readonly ITaskService _tasks;
    private readonly ICustomFieldRepository _fields;
    private readonly IWorkspaceRecords _records;
    private readonly IContactRepository _contactRepository;

    public AssistantRecords(
        AppDbContext db, IWorkspaceModules modules, IAssistantWorkspace workspace, ILeadService leads, IDealService deals,
        IDealLineItemService lines, IContactService contacts, IContactRelationshipService relationships, ICompanyService companies,
        ITaskService tasks, ICustomFieldRepository fields, IWorkspaceRecords records, IContactRepository contactRepository)
    {
        _db = db;
        _modules = modules;
        _workspace = workspace;
        _leads = leads;
        _deals = deals;
        _lines = lines;
        _contacts = contacts;
        _relationships = relationships;
        _companies = companies;
        _tasks = tasks;
        _fields = fields;
        _records = records;
        _contactRepository = contactRepository;
    }

    /// <summary>Who is asking, in which workspace, and how it counts its days.</summary>
    private sealed record Asker(Guid UserId, Guid Org, bool Sales, bool Club, TimeZoneInfo Zone)
    {
        public DateOnly Today { get; } = RegionalSettings.TodayIn(Zone, DateTime.UtcNow);

        /// <summary>A task is late once its whole day has passed, as the task list and the morning brief say it.</summary>
        public bool IsLate(DateTime? due) => due < RegionalSettings.StartOfDayUtc(Today, Zone);

        public string Day(DateTime utc) => LookText.Day(utc, Zone);
        public string? Day(DateTime? utc) => utc is DateTime at ? Day(at) : null;
        public string Time(DateTime utc) => LookText.Time(utc, Zone);
    }

    public async Task<Result<LookRecordDto>> OpenAsync(string kind, Guid id, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var who = new Asker(userId, organizationId,
            await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct),
            await _modules.IsOnAsync(organizationId, WorkspaceModules.Club, ct),
            await _workspace.ZoneAsync(organizationId, ct));
        // Said before anything is looked for: "not found" would read as if the person may not see it.
        if (LookKinds.ModuleOf(kind) is { } module && !LookKinds.In(who.Sales, who.Club).Contains(kind)) return DomainErrors.Modules.Off(module);
        var page = kind switch
        {
            LookKinds.Lead => await LeadAsync(id, who, ct),
            LookKinds.Deal => await DealAsync(id, who, ct),
            LookKinds.Contact => await ContactAsync(id, who, ct),
            LookKinds.Company => await CompanyAsync(id, who, ct),
            LookKinds.Task => await TaskAsync(id, who, ct),
            LookKinds.Contract => await ContractAsync(id, who, ct),
            LookKinds.Colleague => await ColleagueAsync(id, who, ct),
            LookKinds.Meeting => await MeetingRequestAsync(id, who, ct) ?? await EntryAsync(kind, id, who, ct),
            LookKinds.Note or LookKinds.Call or LookKinds.Email => await EntryAsync(kind, id, who, ct),
            LookKinds.Member => await MemberAsync(id, who, ct),
            LookKinds.Applicant => await ApplicantAsync(id, who, ct),
            LookKinds.Event => await EventAsync(id, who, ct),
            LookKinds.PrivateEvent => await PrivateEventAsync(id, who, ct),
            LookKinds.Booking => await BookingAsync(id, who, ct),
            LookKinds.Space => await SpaceAsync(id, who, ct),
            _ => null,
        };
        if (page == null) return DomainErrors.AssistantFind.NotFound;
        // Asked as the app asks before it writes to anybody: whoever said "stop" said it for all their records.
        if (await _contactRepository.IsDoNotContactAsync(who.Org, kind == LookKinds.Lead ? id : null, kind == LookKinds.Contact ? id : null, ct)
            || await _contactRepository.FindDoNotContactAddressAsync(who.Org, page.Addresses, ct) != null)
            page.Fact("doNotContact", true);
        return page.Finish(who);
    }

    private async Task<Page?> LeadAsync(Guid id, Asker who, CancellationToken ct)
    {
        var found = await _leads.GetByIdAsync(id, who.UserId, who.Org, ct);
        if (found.IsFailure) return null;
        var l = found.Value;
        var page = new Page(LookKinds.Lead, id, l.Name, l.IsConverted ? "Converted" : l.Status) { Version = l.Version };
        page.Reach(l.Email, l.Phone);
        page.Reach(l.ContactPersonEmail, l.ContactPersonPhone);
        page.Stranger("message", l.Description);
        page.Fact("type", LeadKinds.TypeLabel(l.EstablishmentType));
        page.Fact("contactPerson", LookText.Join(", ", l.ContactPersonName, l.ContactPersonRole));
        page.Fact("company", l.CompanyName);
        page.Fact("jobTitle", l.JobTitle);
        page.Fact("industry", l.Industry);
        page.Fact("companySize", l.CompanySize);
        page.Fact("seats", l.Seats);
        page.Fact("address", LookText.Join(", ", l.AddressLine, LookText.Join(" ", l.PostalCode, l.City), l.Country));
        page.Fact("website", l.Website);
        page.Fact("language", l.Language);
        page.Fact("source", l.Source);
        page.Fact("introducedBy", l.ReferredByContactName);
        page.Fact("owner", l.AssignedToName);
        page.Fact("madeBy", l.AssignedToUserId != null ? null : await _db.Leads.Where(x => x.Id == id).Select(x => x.User.Name).FirstOrDefaultAsync(ct));
        page.Fact("territory", l.TerritoryName);
        page.Fact("queue", l.QueueName);
        page.Fact("score", l.LeadScore);
        page.Fact("created", who.Day(l.CreatedAtUtc));
        var talk = (await LastTalks.OfLeadsAsync(_db, [id], who.UserId, who.Org, who.Zone, ct))[id];
        page.Fact("lastContact", talk.In(who.Zone));
        page.Fact("converted", who.Day(l.ConvertedAtUtc));
        page.Fact("tracker", LeadTracker.Describe(l.PipelineState));
        // Where it stands, or was lost. The tracker of one lost by its status alone is empty, and would say to call them for the first time.
        var said = LeadStatusDerivation.DeriveStage(LeadStatusDerivation.ParsePipeline(l.PipelineState));
        int? step = l.IsConverted ? null : said.Terminal ? said.Phase : LeadStatusVocabulary.IsLost(l.Status) ? null : LeadPhases.Current(l.PipelineState);
        var contract = ContractStand.Of(await ContractsIn(who).Where(c => c.LeadId == id).Select(ContractDays.Of).ToListAsync(ct), l.PipelineState, who.Zone);
        if (step is int at)
        {
            page.Fact("step", LeadTracker.Steps[at - 1].Name);
            var last = l.LastContactedAt is DateTime spoke ? RegionalSettings.TodayIn(who.Zone, spoke) : (DateOnly?)null;
            page.Fact("nextStep", (said.Terminal ? LeadNextStep.For(l.PipelineState, false, last, who.Today) : ContractStand.NextStep(l.PipelineState, contract, talk, last, who.Today))?.Action);
            page.Fact("lossReason", LeadTracker.LossReason(l.PipelineState));
        }
        page.Fact("emailSequence", await SequenceAsync("lead", id, who, ct));
        await FlexAsync(page, RecordTypes.Lead, who, ct);

        await ContactsAsync(page, c => c.Id == l.ConvertedToContactId || c.Id == l.ReferredByContactId, who, ct,
            contact => contact == l.ReferredByContactId ? "introduced them" : "the same person");
        await CompaniesAsync(page, c => c.Id == l.CompanyId || c.Id == l.ConvertedToCompanyId, who, ct);
        await DealsAsync(page, d => d.Id == l.ConvertedToDealId, who, ct);
        await ContractsAsync(page, c => c.LeadId == id, who, ct);
        page.Fact("contract", contract?.In(who.Zone));
        await MeetingRequestsAsync(page, id, who, ct);
        await TasksAsync(page, t => t.LeadId == id, who, ct);
        await MembersAsync(page, m => m.LeadId == id, who, ct);
        await ApplicantsAsync(page, a => a.LeadId == id, who, ct);

        await TimelineAsync(page, await _db.EntriesOnAsync(LookKinds.Lead, id, who.Org, ct), who, ct);
        await StatusesAsync(page, id, ct);
        return page;
    }

    private async Task<Page?> DealAsync(Guid id, Asker who, CancellationToken ct)
    {
        var found = await _deals.GetByIdAsync(id, who.UserId, who.Org, ct);
        if (found.IsFailure) return null;
        var d = found.Value;
        var page = new Page(LookKinds.Deal, id, d.Name, d.IsWon switch { true => "Won", false => "Lost", _ => d.DealStageName ?? d.Stage ?? "Open" }) { Version = d.Version };
        page.Fact("amount", LookText.Money(d.Amount, d.Currency));
        page.Fact("stage", d.DealStageName ?? d.Stage);
        page.Fact("nextStage", d.IsWon != null ? null : await _db.DealStages.AsNoTracking().Where(s => s.Id == d.DealStageId)
            .Select(here => _db.DealStages.Where(s => s.PipelineId == here.PipelineId && !s.IsLost && s.DisplayOrder > here.DisplayOrder).OrderBy(s => s.DisplayOrder).Select(s => s.Name).FirstOrDefault()).FirstOrDefaultAsync(ct));
        page.Fact("pipeline", d.PipelineName);
        page.Fact("probability", d.Probability);
        page.Fact("owner", d.AssigneeName);
        page.Fact("madeBy", d.AssigneeId != null ? null : await _db.Deals.Where(x => x.Id == id).Select(x => x.User.Name).FirstOrDefaultAsync(ct));
        page.Fact("company", d.CompanyName);
        page.Fact("contact", d.ContactName);
        page.Fact("contactsCompany", d.CompanyId != null ? null : await _db.Contacts.AsNoTracking().Where(c => c.Id == d.ContactId).Select(c => c.Company!.Name).FirstOrDefaultAsync(ct));
        page.Fact("private", d.IsPrivate ? true : null);
        page.Fact("about", LookText.Clip(d.Description));
        page.Fact("created", who.Day(d.CreatedAtUtc));
        // A close date is a day, kept as its UTC midnight.
        page.Fact("closes", d.ExpectedCloseDateUtc?.ToString("yyyy-MM-dd"));
        page.Fact("closedOn", d.IsWon == null ? null : who.Day(d.ClosedAtUtc));
        // A deal opened again keeps the reason it was once lost for.
        page.Fact("lossReason", d.IsWon == false ? LookText.Join(": ", d.ClosedReasonCategory, d.ClosedReason) : null);
        page.Fact("lastContact", (await LastTalks.OfDealsAsync(_db, [id], who.UserId, who.Org, who.Zone, ct))[id].In(who.Zone));
        page.Fact("quietSince", d.IsStale ? who.Day(d.IdleSinceUtc) : null);

        var moves = await _deals.GetStageHistoryAsync(id, who.UserId, who.Org, ct);
        if (moves.IsSuccess)
            page.Fact("stages", moves.Value.Select(m => new
            {
                stage = m.ToStageName,
                since = who.Day(m.ChangedAtUtc),
                days = (int)((m.LeftAtUtc ?? (d.IsWon == null ? null : d.ClosedAtUtc) ?? DateTime.UtcNow) - m.ChangedAtUtc).TotalDays,
                by = m.ChangedByName,
            }).ToList());
        var items = await _lines.ListAsync(who.UserId, who.Org, id, ct);
        if (items.IsSuccess)
            page.Fact("lineItems", items.Value.Select(i => new { name = i.Name, quantity = (double)i.Quantity, unitPrice = LookText.Money(i.UnitPrice, d.Currency) }).ToList());
        await FlexAsync(page, RecordTypes.Deal, who, ct);

        await CompaniesAsync(page, c => c.Id == d.CompanyId, who, ct);
        await ContactsAsync(page, c => c.Id == d.ContactId, who, ct);
        await LeadsAsync(page, l => l.ConvertedToDealId == id, who, ct);
        await ContractsAsync(page, c => c.DealId == id || (c.DealId == null && _db.Leads.Any(l => l.ConvertedToDealId == id && l.Id == c.LeadId)), who, ct);
        await TasksAsync(page, t => t.DealId == id, who, ct);
        await MembersAsync(page, m => m.DealId == id, who, ct);
        await PrivateEventsAsync(page, e => e.DealId == id, who, ct);
        await TimelineAsync(page, await _db.EntriesOnAsync(LookKinds.Deal, id, who.Org, ct), who, ct);
        return page;
    }

    private async Task<Page?> ContactAsync(Guid id, Asker who, CancellationToken ct)
    {
        var found = await _contacts.GetByIdAsync(id, who.UserId, who.Org, ct);
        if (found.IsFailure) return null;
        var c = found.Value;
        var page = new Page(LookKinds.Contact, id, c.Name, c.IsArchived ? "Archived" : null) { Version = c.Version };
        page.Reach(c.Email, c.Phone);
        page.Fact("jobTitle", c.JobTitle);
        page.Fact("company", c.CompanyName);
        page.Fact("prefers", c.PreferredContactMethod);
        page.Fact("about", LookText.Clip(c.Description));
        page.Fact("created", who.Day(c.CreatedAtUtc));
        page.Fact("lastContact", (await LastTalks.OfContactsAsync(_db, [id], who.UserId, who.Org, who.Zone, ct))[id].In(who.Zone));
        page.Fact("emailSequence", await SequenceAsync("contact", id, who, ct));
        await FlexAsync(page, RecordTypes.Contact, who, ct);

        await CompaniesAsync(page, x => x.Id == c.CompanyId, who, ct);
        await LeadsAsync(page, l => l.ConvertedToContactId == id || l.Id == c.ConvertedFromLeadId || l.ReferredByContactId == id, who, ct);
        await DealsAsync(page, d => d.ContactId == id, who, ct);
        await TasksAsync(page, t => t.ContactId == id, who, ct);
        await MembersAsync(page, m => m.ContactId == id, who, ct);
        await ApplicantsAsync(page, a => a.ContactId == id, who, ct);
        await PrivateEventsAsync(page, e => e.ContactId == id, who, ct);
        var family = await _relationships.ListAsync(id, who.UserId, who.Org, ct);
        if (family.IsSuccess)
            foreach (var r in family.Value.Items)
                page.Relate(LookKinds.Contact, r.RelatedContactId, r.RelatedContactName, LookText.Words(r.Type), r.CreatedAtUtc);
        await TimelineAsync(page, await _db.EntriesOnAsync(LookKinds.Contact, id, who.Org, ct), who, ct);
        return page;
    }

    private async Task<Page?> CompanyAsync(Guid id, Asker who, CancellationToken ct)
    {
        var found = await _companies.GetByIdAsync(id, who.UserId, who.Org, ct);
        if (found.IsFailure) return null;
        var c = found.Value;
        var page = new Page(LookKinds.Company, id, c.Name, null) { Version = c.Version };
        page.Fact("website", c.Website ?? c.Domain);
        page.Fact("industry", c.Industry);
        page.Fact("size", c.Size);
        page.Fact("place", c.Location);
        page.Fact("about", LookText.Clip(c.Description));
        page.Fact("created", who.Day(c.CreatedAtUtc));
        page.Fact("lastContact", (await LastTalks.OfCompaniesAsync(_db, [id], who.UserId, who.Org, who.Zone, ct))[id].In(who.Zone));
        await FlexAsync(page, RecordTypes.Company, who, ct);

        await PeopleAsync(page, id, who, ct);
        await ContactsAsync(page, x => x.CompanyId == id, who, ct);
        await LeadsAsync(page, l => l.CompanyId == id, who, ct);
        await DealsAsync(page, d => d.CompanyId == id, who, ct);
        await TasksAsync(page, t => t.Contact!.CompanyId == id || t.Deal!.CompanyId == id || t.Lead!.CompanyId == id, who, ct);
        await PrivateEventsAsync(page, e => e.CompanyId == id, who, ct);
        await CompanyMembershipsAsync(page, id, who, ct);
        await TimelineAsync(page, await _db.EntriesOnAsync(LookKinds.Company, id, who.Org, ct), who, ct);
        return page;
    }

    private async Task<Page?> TaskAsync(Guid id, Asker who, CancellationToken ct)
    {
        var found = await _tasks.GetByIdAsync(id, who.UserId, who.Org, ct);
        if (found.IsFailure) return null;
        var t = found.Value;
        var page = new Page(LookKinds.Task, id, t.Title, LookText.Words(t.Status));
        page.Fact("due", AssistantWorkReads.DueOf(t.DueDateUtc, who.Zone));
        page.Fact("late", t.Status is not ("completed" or "cancelled") && who.IsLate(t.DueDateUtc) ? true : null);
        page.Fact("reminder", t.ReminderDateUtc);
        page.Fact("priority", t.Priority == "none" ? null : t.Priority);
        page.Fact("owner", t.AssigneeName);
        page.Fact("madeBy", t.AssigneeId != null ? null : await _db.TaskItems.Where(x => x.Id == id).Select(x => x.User.Name).FirstOrDefaultAsync(ct));
        page.Fact("repeats", t.Recurrence);
        page.Fact("created", who.Day(t.CreatedAtUtc));
        page.Fact("doneOn", who.Day(t.CompletedAtUtc));
        // Its description and notes stay in the app; that there is more is worth saying.
        page.Fact("moreInTheApp", string.IsNullOrWhiteSpace(t.Description) && string.IsNullOrWhiteSpace(t.Notes) ? null : true);

        await LeadsAsync(page, l => l.Id == t.LeadId, who, ct);
        await DealsAsync(page, d => d.Id == t.DealId, who, ct);
        await ContactsAsync(page, c => c.Id == t.ContactId, who, ct);
        if ((await TaskMembers.OfAsync(_db, [id], who.Org, ct)).TryGetValue(id, out var member)) await MembersAsync(page, m => m.Id == member.Id, who, ct);
        foreach (var c in await _db.TaskComments.AsNoTracking().Where(c => c.TaskItemId == id)
            .Select(c => new { c.CreatedAtUtc, c.Author.Name, c.Body }).ToListAsync(ct))
            page.Happened(c.CreatedAtUtc, "comment", c.Name, c.Body);
        return page;
    }

    private async Task<Page?> ContractAsync(Guid id, Asker who, CancellationToken ct)
    {
        var c = await ContractsIn(who).Where(x => x.Id == id)
            .Select(x => new
            {
                x.Title, x.Status, x.CounterpartyName, x.CounterpartyEmail, x.MembershipTier, x.LeadId, x.DealId,
                x.CreatedAtUtc, x.SentAtUtc, x.FirstViewedAtUtc, x.ClientSignedAtUtc, x.CounterSignedAtUtc, x.UpdatedAtUtc, HasReason = x.ClosedReason != null,
            }).FirstOrDefaultAsync(ct);
        if (c == null) return null;
        var page = new Page(LookKinds.Contract, id, c.Title, LookText.Words(c.Status));
        page.Reach(c.CounterpartyEmail, null);
        page.Fact("with", c.CounterpartyName);
        page.Fact("tier", c.MembershipTier);
        page.Fact("created", who.Day(c.CreatedAtUtc));
        page.Fact("sent", who.Day(c.SentAtUtc));
        page.Fact("opened", who.Day(c.FirstViewedAtUtc));
        page.Fact("signedByThem", who.Day(c.ClientSignedAtUtc));
        page.Fact("signedByUs", who.Day(c.CounterSignedAtUtc));
        // Nothing changes on it any more once it has ended. Why it did is not told: only that somebody wrote it down.
        page.Fact(c.Status == ContractStatuses.Declined ? "declinedOn" : "voidedOn", c.Status is ContractStatuses.Declined or ContractStatuses.Voided ? who.Day(c.UpdatedAtUtc) : null);
        page.Fact("reasonWritten", c.HasReason ? true : null);
        page.Fact("waitingDays", c.Status == ContractStatuses.Sent && c.SentAtUtc is DateTime sent ? who.Today.DayNumber - RegionalSettings.TodayIn(who.Zone, sent).DayNumber : null);
        await LeadsAsync(page, l => l.Id == c.LeadId, who, ct);
        await DealsAsync(page, d => d.Id == c.DealId, who, ct);
        return page;
    }

    private async Task<Page?> ColleagueAsync(Guid id, Asker who, CancellationToken ct)
    {
        var person = (await _workspace.PeopleAsync(who.Org, ct)).FirstOrDefault(p => p.Id == id);
        if (person == null) return null;
        var page = new Page(LookKinds.Colleague, id, person.Name, null);
        page.Fact("team", person.Team);
        page.Fact("role", person.Role);
        page.Fact("mayDo", person.MayDo);
        page.Fact("mayGetWork", person.MayGetWork);
        page.Fact("email", person.Email);
        return page;
    }

    /// <summary>A meeting asked for or booked on the workspace's website.</summary>
    private async Task<Page?> MeetingRequestAsync(Guid id, Asker who, CancellationToken ct)
    {
        if (!who.Sales) return null;
        var m = await _db.MeetingBookings.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.OrganizationId == who.Org, ct);
        if (m == null) return null;
        var lead = await _db.Leads.AsNoTracking().Where(l => l.Id == m.LeadId && l.OrganizationId == who.Org).Select(l => l.Name).FirstOrDefaultAsync(ct);
        var page = new Page(LookKinds.Meeting, id, lead == null ? "Meeting" : $"Meeting with {lead}", LookText.Words(m.Status));
        page.Fact("starts", m.StartsAtUtc);
        page.Fact("minutes", m.DurationMinutes);
        page.Fact("how", LookText.Words(m.MeetingType));
        page.Fact("askedOn", who.Day(m.CreatedAtUtc));
        var waits = m.Status == MeetingBookingStatuses.Requested;
        page.Fact("waitsForAnswer", waits ? true : null);
        page.Fact("whoCanAnswer", waits && !await AssistantWorkReads.AnswersRequestsAsync(_db, who.Org, ct)
            ? "nobody in CadenceE, which is not connected to the website that writes to the person: an administrator of the website can" : null);
        page.Fact("answeredOn", who.Day(m.DecidedAtUtc));
        page.Fact("answeredBy", await NameAsync(m.DecidedByUserId, ct));
        page.Stranger("place", m.Place);
        // What the website reported with it is on the timeline under the same id.
        var report = await _db.Activities.AsNoTracking().Where(a => a.Id == id && a.OrganizationId == who.Org).Select(a => a.Body).FirstOrDefaultAsync(ct);
        page.Stranger("message", MeetingBookingService.MessageIn(report, m.BookingId));
        await LeadsAsync(page, l => l.Id == m.LeadId, who, ct);
        await TimelineAsync(page, a => a.Id == id, who, ct);
        return page;
    }

    /// <summary>One entry of the timeline: a note, a call, an e-mail or a meeting somebody logged.</summary>
    private async Task<Page?> EntryAsync(string kind, Guid id, Asker who, CancellationToken ct)
    {
        var a = await _db.TimelineOf(who.UserId, who.Org).Where(x => x.Id == id)
            .Select(x => new
            {
                x.Type, x.Subject, x.Body, x.OccurredAtUtc, x.Outcome, x.DurationMinutes, x.Direction, x.Participants,
                x.LeadId, x.DealId, x.ContactId, Who = x.User.Name, FromTheWebsite = _db.MeetingBookings.Any(m => m.Id == x.Id),
            }).FirstOrDefaultAsync(ct);
        if (a == null || LookKinds.OfActivity(a.Type) != kind) return null;
        var theirs = a.FromTheWebsite || AssistantTimeline.IsReply(a.Type, a.Direction);
        var page = new Page(kind, id, string.IsNullOrWhiteSpace(a.Subject) ? LookText.Words(a.Type)! : a.Subject, LookText.Words(a.Outcome));
        page.Fact("when", a.OccurredAtUtc);
        page.Fact("type", LookText.Words(a.Type));
        page.Fact("by", theirs ? null : a.Who);
        page.Fact("minutes", a.DurationMinutes);
        page.Fact("direction", ActivityFacts.HasDirection(a.Type) ? a.Direction ?? LookHistoryDto.NotKnown : null);
        page.Fact("participants", a.Participants);
        if (theirs) page.Stranger("text", a.Body);
        else page.Fact("text", LookText.Clip(a.Body, LookText.WholeText));
        await LeadsAsync(page, l => l.Id == a.LeadId, who, ct);
        await DealsAsync(page, d => d.Id == a.DealId, who, ct);
        await ContactsAsync(page, c => c.Id == a.ContactId, who, ct);
        return page;
    }

    // ── What hangs on a record ──────────────────────────────────────────────

    private async Task LeadsAsync(Page page, Expression<Func<Lead, bool>> which, Asker who, CancellationToken ct)
    {
        if (!who.Sales) return;
        foreach (var l in await _db.Leads.AsNoTracking().Where(l => l.OrganizationId == who.Org).Where(which)
            .Select(l => new { l.Id, l.Name, l.Status, l.IsConverted, l.ReferredByContactId, l.CreatedAtUtc }).ToListAsync(ct))
            page.Relate(LookKinds.Lead, l.Id, l.Name,
                LookText.Join(", ", l.ReferredByContactId == page.Id ? "introduced by them" : null, l.IsConverted ? "Converted" : l.Status), l.CreatedAtUtc);
    }

    private async Task ContactsAsync(Page page, Expression<Func<Contact, bool>> which, Asker who, CancellationToken ct, Func<Guid, string>? asWhat = null)
    {
        foreach (var c in await _db.Contacts.AsNoTracking().Where(c => c.OrganizationId == who.Org).Where(which)
            .Select(c => new { c.Id, c.Name, c.JobTitle, c.IsArchived, c.CreatedAtUtc }).ToListAsync(ct))
            page.Relate(LookKinds.Contact, c.Id, c.Name, LookText.Join(", ", asWhat?.Invoke(c.Id), c.JobTitle, c.IsArchived ? "archived" : null), c.CreatedAtUtc);
    }

    /// <summary>Who works at a company and how to reach each of them. None is marked as the one to call; those archived come last.</summary>
    private async Task PeopleAsync(Page page, Guid companyId, Asker who, CancellationToken ct)
    {
        var contacts = _db.Contacts.AsNoTracking().Where(c => c.OrganizationId == who.Org);
        var there = contacts.Where(c => c.CompanyId == companyId);
        var people = await there.OrderBy(c => c.IsArchived).ThenBy(c => c.Name).ThenBy(c => c.Id).Take(Page.MaxRelated)
            .Select(c => new
            {
                c.Id, c.Name, c.JobTitle, c.Email, c.Phone, c.IsArchived,
                Stopped = c.DoNotContact || (c.Email != "" && contacts.Any(x => x.DoNotContact && x.Email.Trim().ToLower() == c.Email.Trim().ToLower())),
            }).ToListAsync(ct);
        page.Fact("people", people.Select(c => new
        {
            contactId = c.Id, name = c.Name, jobTitle = LookText.Clip(c.JobTitle), email = LookText.Clip(c.Email), phone = LookText.Clip(c.Phone),
            archived = c.IsArchived ? true : (bool?)null, doNotContact = c.Stopped ? true : (bool?)null,
        }).ToList());
        page.Fact("morePeople", people.Count < Page.MaxRelated ? null : await there.CountAsync(ct) - people.Count is > 0 and var more ? more : null);
    }

    private async Task CompaniesAsync(Page page, Expression<Func<Company, bool>> which, Asker who, CancellationToken ct)
    {
        foreach (var c in await _db.Companies.AsNoTracking().Where(c => c.OrganizationId == who.Org).Where(which)
            .Select(c => new { c.Id, c.Name, c.Industry, c.CreatedAtUtc }).ToListAsync(ct))
            page.Relate(LookKinds.Company, c.Id, c.Name, c.Industry, c.CreatedAtUtc);
    }

    private async Task DealsAsync(Page page, Expression<Func<Deal, bool>> which, Asker who, CancellationToken ct)
    {
        if (!who.Sales) return;
        foreach (var d in await _db.Deals.AsNoTracking().VisibleTo(_db, who.UserId, who.Org).Where(which)
            .Select(d => new { d.Id, d.Name, d.Amount, d.Currency, Stage = d.DealStage != null ? d.DealStage.Name : d.Stage, d.IsWon, d.CreatedAtUtc }).ToListAsync(ct))
            page.Relate(LookKinds.Deal, d.Id, d.Name,
                LookText.Join(", ", LookText.Money(d.Amount, d.Currency), d.IsWon switch { true => "won", false => "lost", _ => d.Stage }), d.CreatedAtUtc);
    }

    /// <summary>The open ones: what is done is history.</summary>
    private async Task TasksAsync(Page page, Expression<Func<TaskItem, bool>> which, Asker who, CancellationToken ct)
    {
        foreach (var t in await _db.TaskItems.AsNoTracking().VisibleTo(_db, who.UserId, who.Org)
            .Where(t => !t.Completed && t.Status != TaskStatus.Completed && t.Status != TaskStatus.Cancelled).Where(which)
            .Select(t => new { t.Id, t.Title, t.DueDateUtc, Owner = t.Assignee != null ? t.Assignee.Name : null, Maker = t.User.Name }).ToListAsync(ct))
            page.Relate(LookKinds.Task, t.Id, t.Title,
                LookText.Join(", ", t.DueDateUtc == null ? "no day" : who.IsLate(t.DueDateUtc) ? "late" : "due", t.Owner ?? $"given to nobody, made by {t.Maker}"), t.DueDateUtc);
    }

    /// <summary>A contract is as hidden as the private deal it belongs to.</summary>
    private IQueryable<Contract> ContractsIn(Asker who)
    {
        var deals = _db.Deals.VisibleTo(_db, who.UserId, who.Org);
        return _db.Contracts.AsNoTracking().Where(c => c.OrganizationId == who.Org && (c.DealId == null || deals.Any(d => d.Id == c.DealId)));
    }

    private async Task ContractsAsync(Page page, Expression<Func<Contract, bool>> which, Asker who, CancellationToken ct)
    {
        if (!who.Sales) return;
        var contracts = await ContractsIn(who).Where(which).OrderByDescending(c => c.CreatedAtUtc)
            .Select(c => new { c.Id, c.Title, c.Status, At = c.CounterSignedAtUtc ?? c.ClientSignedAtUtc ?? c.SentAtUtc ?? c.CreatedAtUtc }).ToListAsync(ct);
        foreach (var c in contracts) page.Relate(LookKinds.Contract, c.Id, c.Title, LookText.Words(c.Status), c.At);
        page.Fact("contract", LookText.Words(contracts.FirstOrDefault()?.Status));
    }

    private async Task MeetingRequestsAsync(Page page, Guid leadId, Asker who, CancellationToken ct)
    {
        foreach (var m in await _db.MeetingBookings.AsNoTracking().Where(m => m.OrganizationId == who.Org && m.LeadId == leadId)
            .Select(m => new { m.Id, m.Status, m.StartsAtUtc }).ToListAsync(ct))
            page.Relate(LookKinds.Meeting, m.Id, "Meeting", LookText.Join(", ", LookText.Words(m.Status), who.Time(m.StartsAtUtc)), m.StartsAtUtc);
    }

    /// <summary>"Welcome, step 2 of 5, next on 2026-12-29": the prepared e-mails that are still going out to them.</summary>
    private async Task<string?> SequenceAsync(string targetType, Guid id, Asker who, CancellationToken ct)
    {
        if (!who.Sales) return null;
        var running = await (
            from e in _db.OutreachEnrollments.AsNoTracking()
            join s in _db.OutreachSequences.AsNoTracking() on e.SequenceId equals s.Id
            where e.OrganizationId == who.Org && e.TargetType == targetType && e.TargetId == id && (e.Status == "active" || e.Status == "paused")
            orderby e.EnrolledAtUtc descending
            select new { s.Name, Steps = s.Steps.Count, e.CurrentStep, e.Status, e.NextActionAtUtc }).FirstOrDefaultAsync(ct);
        return running == null ? null : LookText.Join(", ", running.Name, $"step {Math.Min(running.CurrentStep + 1, running.Steps)} of {running.Steps}",
            running.Status == "paused" ? "paused" : running.NextActionAtUtc is DateTime next ? $"next on {who.Day(next)}" : null);
    }

    /// <summary>What a workspace adds to a record: its tags, its own fields and the names of its files.</summary>
    private async Task FlexAsync(Page page, string type, Asker who, CancellationToken ct)
    {
        page.Fact("tags", await _db.RecordTags.AsNoTracking().Where(t => t.OrganizationId == who.Org && t.RecordId == page.Id)
            .Select(t => t.Tag.Name).OrderBy(n => n).ToListAsync(ct));
        page.Fact("files", await _db.Attachments.AsNoTracking().Where(a => a.OrganizationId == who.Org && a.EntityType == type && a.RecordId == page.Id)
            .OrderByDescending(a => a.UploadedAtUtc).Select(a => a.FileName).Take(Page.MaxRelated).ToListAsync(ct));
        var fields = await _fields.ListDefinitionsAsync(who.UserId, who.Org, type, ct);
        if (fields.Count == 0) return;
        var values = (await _fields.EntriesAsync(type, [page.Id], ct)).ToLookup(v => v.FieldId);
        var own = new Dictionary<string, string>();
        foreach (var field in fields)
        {
            var rows = values[field.Id].ToList();
            // A record the caller may not see is not named, nor given by its id.
            var linked = rows.Where(r => r.LinkId != null).Select(r => r.LinkId!.Value).ToList();
            var names = linked.Count == 0 ? null : await _records.NamesAsync(field.LinkEntityType ?? "", linked, who.UserId, who.Org, ct);
            if (names is { Count: 0 }) continue;
            var text = CustomFieldValues.Text(field, rows, names);
            if (text.Length > 0) own[field.Label] = LookText.Clip(text)!;
        }
        page.Fact("ownFields", own);
    }

    private async Task TimelineAsync(Page page, Expression<Func<Activity, bool>> which, Asker who, CancellationToken ct)
    {
        var entries = _db.TimelineOf(who.UserId, who.Org).Where(which);
        var newest = await entries.ReadAsync(_db, who.Org, 0, Page.MaxHistory, who.Sales, page.Id, ct);
        page.Happened(newest, newest.Count < Page.MaxHistory ? 0 : await entries.CountAsync(ct) - newest.Count);
    }

    private async Task StatusesAsync(Page page, Guid leadId, CancellationToken ct)
    {
        var moves = await _db.LeadStatusEvents.AsNoTracking().Where(e => e.LeadId == leadId).ToListAsync(ct);
        var ids = moves.Where(m => m.ChangedByUserId != null).Select(m => m.ChangedByUserId!.Value).Distinct().ToList();
        var names = await _db.Users.AsNoTracking().Where(u => ids.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, ct);
        foreach (var m in moves)
            page.Happened(m.ChangedAtUtc, "status", m.ChangedByUserId is Guid by ? names.GetValueOrDefault(by) : null,
                string.IsNullOrEmpty(m.FromStatus) ? m.ToStatus : $"{m.FromStatus} → {m.ToStatus}");
    }

    private async Task<string?> NameAsync(Guid? userId, CancellationToken ct) =>
        userId == null ? null : await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Name).FirstOrDefaultAsync(ct);

    /// <summary>A record being put together: only what says something, newest first, and never more than fits.</summary>
    private sealed class Page(string kind, Guid id, string title, string? state)
    {
        public const int MaxRelated = 30;
        public const int MaxHistory = 20;

        private readonly List<string> _emails = [], _phones = [], _kept = [];
        private readonly Dictionary<string, object> _facts = [];
        private readonly Dictionary<string, string> _strangers = [];
        private readonly List<(string Kind, Guid Id, string Title, string? Detail, DateTime? At)> _related = [];
        private readonly List<LookHistoryDto> _history = [];
        private int _moreHistory;

        public Guid Id => id;
        public IReadOnlyCollection<string> Addresses => [.. _emails, .. _kept];
        public Guid? Version { get; init; }

        public void Reach(string? email, string? phone)
        {
            if (!string.IsNullOrWhiteSpace(email)) _emails.Add(email.Trim());
            if (!string.IsNullOrWhiteSpace(phone)) _phones.Add(phone.Trim());
        }

        /// <summary>For somebody whose e-mail and phone are not shown: which of them the app has. Without a word it would look as if it had none.</summary>
        public void KeepInTheApp(string? email, string? phone)
        {
            if (!string.IsNullOrWhiteSpace(email)) _kept.Add(email.Trim());
            Fact("onlyInTheApp", new[] { string.IsNullOrWhiteSpace(phone) ? null : "phone", string.IsNullOrWhiteSpace(email) ? null : "email" }.OfType<string>().ToList());
        }

        public void Fact(string name, object? value)
        {
            if (value is not (null or "" or System.Collections.ICollection { Count: 0 })) _facts[name] = value is DateTime at ? LookText.Utc(at) : value;
        }

        /// <summary>As many as are related at most, and that there are more.</summary>
        public void List(string name, IReadOnlyList<string> all) =>
            Fact(name, all.Take(MaxRelated).Concat(all.Count > MaxRelated ? [$"and {all.Count - MaxRelated} more"] : []).ToList());

        public void Stranger(string name, string? text)
        {
            if (!string.IsNullOrWhiteSpace(text)) _strangers[name] = LookText.Clip(text, LookText.WholeText)!;
        }

        public void Relate(string kindOf, Guid idOf, string titleOf, string? detail, DateTime? at) => _related.Add((kindOf, idOf, titleOf, detail, at));

        public void Happened(DateTime when, string what, string? who, string? text, string? kindOf = null, Guid? idOf = null) =>
            _history.Add(new LookHistoryDto(LookText.Utc(when), what, who, LookText.Clip(text), Kind: kindOf, Id: idOf));

        /// <summary>The newest of several, and how many more there are.</summary>
        public void Happened(IEnumerable<LookHistoryDto> newest, int more)
        {
            _history.AddRange(newest);
            _moreHistory += more;
        }

        public LookRecordDto Finish(Asker who)
        {
            var all = _related.DistinctBy(r => (r.Kind, r.Id)).ToList();
            // The newest of each kind in turn, so a company's hundred contacts do not hide its deals.
            var related = all.GroupBy(r => r.Kind)
                .SelectMany(g => g.OrderByDescending(r => r.At).Select((Row, Place) => (Row, Place)))
                .OrderBy(r => r.Place).Take(MaxRelated).Select(r => r.Row)
                .OrderByDescending(r => r.At).ThenBy(r => r.Id)
                .Select(r => new LookRelatedDto(r.Kind, r.Id, r.Title, r.Detail, who.Day(r.At))).ToList();
            var history = _history.OrderByDescending(h => h.When).Take(MaxHistory).ToList();
            return new LookRecordDto(
                kind, id, title, state, _emails.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), _phones.Distinct().ToList(), _facts, _strangers,
                related, all.Count - related.Count, history, _history.Count - history.Count + _moreHistory, Version);
        }
    }
}
