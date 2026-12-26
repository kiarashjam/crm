using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Assistant.Search;
using Microsoft.EntityFrameworkCore;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantSearch"/>
/// <remarks>
/// <para>
/// SQL Server cannot look for a name the way it sounds, so what the workspace's records say is
/// read once, a few narrow columns of each table, and kept for a minute (<see cref="SearchMemory"/>);
/// Search.cs does the matching. The whole team is answered from that one copy: what one of them
/// may not see is asked of the database at every search and taken out before anything is found,
/// counted or hinted at. That is somebody else's private deal with its notes, tasks and contracts,
/// and every record of a module that is off.
/// </para>
/// <para>
/// Never read here, so it cannot come out: what members owe, notes about members and applicants,
/// a member's tags, the text of a contract, and a task's description and notes (a rule writes there
/// what a member owes). A member's e-mail and phone find them and are not shown. So does a colleague's e-mail, which is
/// shown only where two of them have one name. A guest of an event has no page of their own: their name finds the event,
/// and a member's name finds the member.
/// </para>
/// </remarks>
public sealed class AssistantSearch : IAssistantSearch
{
    private const int Long = 2000; // of a longer text its beginning is enough
    private const int DaysBack = 400; // older bookings are not what anybody means
    private const int FirstWords = 100; // of an e-mail, to know it again

    private readonly AppDbContext _db;
    private readonly IWorkspaceModules _modules;
    private readonly IAssistantWorkspace _workspace;
    private readonly SearchMemory _memory;

    public AssistantSearch(AppDbContext db, IWorkspaceModules modules, IAssistantWorkspace workspace, SearchMemory memory)
    {
        _db = db;
        _modules = modules;
        _workspace = workspace;
        _memory = memory;
    }

    public async Task<Result<LookFoundDto>> FindAsync(LookSearchQuery query, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var words = (query.Words ?? []).Where(w => !string.IsNullOrWhiteSpace(w)).ToList();
        if (words.Count == 0) return DomainErrors.AssistantFind.Invalid("Say in words what to look for.");
        if (words.Count > LookWords.MaxWordings || words.Any(w => w.Length > LookWords.MaxLetters))
            return DomainErrors.AssistantFind.Invalid($"Say it in at most {LookWords.MaxWordings} ways, each of at most {LookWords.MaxLetters} letters.");
        // A kind that only our other systems have, or a module that is off, is no mistake: "looked" says what was searched.
        if (query.Kinds?.FirstOrDefault(k => !SearchIndex.Kinds.Contains(k)) is { } unknown)
            return DomainErrors.AssistantFind.UnknownChoice("kind", unknown, LookKinds.All);

        var (index, visible, looked) = await OpenAsync(words, query.Kinds, userId, organizationId, ct);
        var answer = index.Find(words, Math.Clamp(query.Take ?? 10, 1, 100), visible);

        // Whether they were contacted, and which task of theirs is late, is asked for now and for this person: the copy is the whole team's, and a talk can be on a private deal.
        var zone = await _workspace.ZoneAsync(organizationId, ct);
        var members = await MemberGlance.OfAsync(_db, organizationId, Of(LookKinds.Member), zone, ct);
        List<Guid> Of(string kind) => answer.Found.Where(h => h.Kind == kind).Select(h => Guid.Parse(h.Id)).ToList();
        var (leads, contacts, deals) = (Of(LookKinds.Lead), Of(LookKinds.Contact), Of(LookKinds.Deal));
        var talks = new Dictionary<string, IReadOnlyDictionary<Guid, LastTalk>>
        {
            [LookKinds.Lead] = await LastTalks.OfLeadsAsync(_db, leads, userId, organizationId, zone, ct),
            [LookKinds.Contact] = await LastTalks.OfContactsAsync(_db, contacts, userId, organizationId, zone, ct),
            [LookKinds.Deal] = await LastTalks.OfDealsAsync(_db, deals, userId, organizationId, zone, ct),
        };
        var today = RegionalSettings.StartOfDayUtc(RegionalSettings.TodayIn(zone, DateTime.UtcNow), zone);
        var late = (await _db.TaskItems.AsNoTracking().VisibleTo(_db, userId, organizationId)
            .Where(t => !t.Completed && t.Status != TaskStatus.Completed && t.Status != TaskStatus.Cancelled && t.DueDateUtc < today
                && ((t.LeadId != null && leads.Contains(t.LeadId.Value)) || (t.ContactId != null && contacts.Contains(t.ContactId.Value)) || (t.DealId != null && deals.Contains(t.DealId.Value))))
            .Select(t => new { t.Title, t.DueDateUtc, t.LeadId, t.ContactId, t.DealId }).ToListAsync(ct))
            .SelectMany(t => new[] { t.LeadId, t.ContactId, t.DealId }.OfType<Guid>().Select(on => (On: on, t.Title, Due: t.DueDateUtc!.Value))).OrderBy(t => t.Due).ToLookup(t => t.On);
        // Whoever promises an answer to a request that nobody can answer here is refused only at the end.
        var meetings = Of(LookKinds.Meeting);
        var there = meetings.Count == 0 || await AssistantWorkReads.AnswersRequestsAsync(_db, organizationId, ct) ? []
            : await _db.MeetingBookings.AsNoTracking().Where(m => m.OrganizationId == organizationId && m.Status == MeetingBookingStatuses.Requested && meetings.Contains(m.Id)).Select(m => m.Id).ToListAsync(ct);
        string? Detail(SearchHit h)
        {
            var id = Guid.Parse(h.Id);
            if (there.Contains(id)) return LookText.Join(", ", h.Detail, "can only be answered on the website");
            return !talks.TryGetValue(h.Kind, out var last) ? h.Detail : LookText.Join(", ",
                [h.Detail, .. late[id].Take(2).Select(t => $"task \"{LookText.Clip(t.Title, FirstWords)}\" late since {LookText.Day(t.Due, zone)}"), $"last contact: {last[id].In(zone, inFull: false)}"]);
        }
        return new LookFoundDto(
            answer.Found.Select(h => new LookHitDto(h.Kind, Guid.Parse(h.Id), h.Title, LookText.Join(", ", Detail(h), members.GetValueOrDefault(Guid.Parse(h.Id))), h.Date?.ToString("yyyy-MM-dd"), h.Fit, h.Score, h.Matched, h.Quote)).ToList(),
            answer.Counts, answer.Words, looked);
    }

    public async Task<IReadOnlyList<LookWordDto>> EachWordAsync(string words, IReadOnlyList<string> kinds, Guid userId, Guid organizationId, bool inNames = false, CancellationToken ct = default)
    {
        var (index, visible, _) = await OpenAsync([words], kinds, userId, organizationId, ct);
        return LookText.Telling(words).Select(w =>
        {
            var word = new LookWords(w);
            return new LookWordDto(w, index.Fitting([w], r => visible(r) && (!inNames || word.Name(r))).Select(Guid.Parse).ToList());
        }).ToList();
    }

    public async Task<IReadOnlyList<IReadOnlyList<LookWordDto>>> InTextsAsync(IReadOnlyList<string> wordings, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var (copy, maySee, _) = await CopyAsync(userId, organizationId, ct);
        return wordings.Select(words => LookText.Telling(words).Select(w => new LookWordDto(w, copy.Texts.Value.Fitting([w], maySee).Select(Guid.Parse).ToList())).ToList()).Where(words => words.Count > 0).ToList();
    }

    /// <summary>What of the workspace's copy is of these kinds, and may be seen by this person now.</summary>
    /// <param name="words">
    /// What is asked. A colleague is looked at with their address only when all of it stands there: it ends with the name of
    /// the company, which would find the whole team.
    /// </param>
    private async Task<(SearchIndex Index, Func<SearchRecord, bool> Visible, IReadOnlyList<string> Looked)> OpenAsync(
        IReadOnlyList<string> words, IReadOnlyList<string>? kinds, Guid userId, Guid organizationId, CancellationToken ct)
    {
        var (copy, maySee, sales) = await CopyAsync(userId, organizationId, ct);
        var there = LookKinds.In(sales, await _modules.IsOnAsync(organizationId, WorkspaceModules.Club, ct));
        var looked = kinds is { Count: > 0 } ? there.Where(kinds.Contains).ToList() : there;
        var addressed = copy.Addresses.Where(a => words.Any(w => w.Contains(a.Value, StringComparison.OrdinalIgnoreCase))).Select(a => a.Key).ToHashSet();
        return (copy.Index, r => looked.Contains(r.Kind) && maySee(r) && (r.Kind != LookKinds.Colleague || addressed.Contains(r.Id) == r.Fields.Any(f => f.Name.Length == 0)), looked);
    }

    /// <summary>The workspace's copy, without what is on a private deal that this person may not see now.</summary>
    private async Task<(SearchCopy Copy, Func<SearchRecord, bool> MaySee, bool Sales)> CopyAsync(Guid userId, Guid organizationId, CancellationToken ct)
    {
        var sales = await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct);
        var copy = await _memory.GetAsync(organizationId, sales, () => ReadAsync(organizationId, sales, ct), ct);
        var theirs = _db.Deals.VisibleTo(_db, userId, organizationId);
        var privateDeals = await _db.Deals.Where(d => d.OrganizationId == organizationId && d.IsPrivate)
            .Select(d => new { d.Id, Seen = theirs.Any(t => t.Id == d.Id) }).ToDictionaryAsync(d => d.Id.ToString(), d => d.Seen, ct);
        if (copy.Left is { Count: > 0 } left)
        {
            List<Guid> theirsToo =
            [
                .. await _db.TaskItems.VisibleTo(_db, userId, organizationId).Where(t => left.Contains(t.Id)).Select(t => t.Id).ToListAsync(ct),
                .. await _db.Activities.VisibleTo(_db, userId, organizationId).Where(a => left.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct),
                .. await _db.Contracts.VisibleTo(_db, userId, organizationId).Where(c => left.Contains(c.Id)).Select(c => c.Id).ToListAsync(ct),
            ];
            foreach (var id in theirsToo) privateDeals[id.ToString()] = true;
        }
        // One that is not private now must have been open when the copy was made: a private one that was deleted since is nobody's to find.
        return (copy, r => r.Under == null || (privateDeals.TryGetValue(r.Under, out var seen) ? seen : copy.OpenDeals.Contains(r.Under)), sales);
    }

    /// <summary>
    /// Everything that can be found in this workspace. Names are put together here and not in SQL,
    /// so each table is read once. How much a hit in a field counts is explained at <see cref="SearchField"/>.
    /// </summary>
    /// <param name="sales">Without the Sales module what is on a lead or a deal does not name it.</param>
    private async Task<SearchCopy> ReadAsync(Guid org, bool sales, CancellationToken ct)
    {
        var zone = await _workspace.ZoneAsync(org, ct);
        var records = new List<SearchRecord>();
        var written = new List<(Guid Id, Guid? Deal, string? Subject, string? Text)>();
        void Add(string kind, Guid id, string? title, string? detail, DateTime? utc, SearchField[] fields, string?[]? phones = null, decimal? amount = null, Guid? sameAs = null, Guid? deal = null) =>
            records.Add(new SearchRecord(kind, id.ToString(), title ?? "", detail, Array.FindAll(fields, f => !string.IsNullOrWhiteSpace(f.Text)), phones, amount is > 0 ? [amount.Value] : null,
                utc is DateTime at ? TimeZoneInfo.ConvertTimeFromUtc(LookText.Utc(at), zone) : null, sameAs?.ToString(), deal?.ToString()));
        static string? Say(params string?[] parts) => LookText.Join(", ", parts);
        // What a deleted private deal left behind stands under itself.
        var left = new List<Guid>();
        Guid? Under(Guid id, Guid? deal, bool isPrivate)
        {
            if (deal != null || !isPrivate) return deal;
            left.Add(id);
            return id;
        }

        var companies = await _db.Companies.AsNoTracking().Where(c => c.OrganizationId == org).Select(c => new { c.Id, c.Name, c.Domain, c.Industry, c.Location, c.Description, c.CreatedAtUtc }).ToListAsync(ct);
        var contacts = await _db.Contacts.AsNoTracking().Where(c => c.OrganizationId == org)
            .Select(c => new { c.Id, c.Name, c.Email, c.Phone, c.JobTitle, c.CompanyId, c.ConvertedFromLeadId, About = c.Description!.Length > Long ? c.Description.Substring(0, Long) : c.Description, c.IsArchived, c.CreatedAtUtc }).ToListAsync(ct);
        var leads = await _db.Leads.AsNoTracking().Where(l => l.OrganizationId == org)
            .Select(l => new { l.Id, l.Name, l.Email, l.Phone, l.CompanyId, l.JobTitle, l.City, l.Source, l.Status, With = l.AssignedToUser!.Name, l.ContactPersonName, l.ContactPersonEmail, l.ContactPersonPhone, l.Description, l.CreatedAtUtc }).ToListAsync(ct);
        var deals = await _db.Deals.AsNoTracking().Where(d => d.OrganizationId == org)
            .Select(d => new { d.Id, d.Name, d.CompanyId, d.ContactId, d.Amount, d.Currency, d.Description, Stage = d.DealStage != null ? d.DealStage.Name : d.Stage, d.IsWon, d.IsPrivate, d.CreatedAtUtc }).ToListAsync(ct);
        var currency = await _db.Organizations.AsNoTracking().Where(o => o.Id == org).Select(o => o.Currency).FirstOrDefaultAsync(ct);
        var companyNames = companies.ToDictionary(c => c.Id, c => c.Name);
        var towns = companies.Where(c => !string.IsNullOrWhiteSpace(c.Location)).ToDictionary(c => c.Id, c => c.Location!);
        var contactNames = contacts.ToDictionary(c => c.Id, c => c.Name);
        var leadNames = sales ? leads.ToDictionary(l => l.Id, l => l.Name) : [];
        var dealNames = sales ? deals.ToDictionary(d => d.Id, d => d.Name) : [];
        var dealContacts = sales ? deals.ToDictionary(d => d.Id, d => d.ContactId) : [];
        static string? NameOf(Dictionary<Guid, string> names, Guid? id) => id is Guid known ? names.GetValueOrDefault(known) : null;

        var tags = (await _db.RecordTags.AsNoTracking().Where(t => t.OrganizationId == org && t.EntityType != RecordTypes.Member).Select(t => new { t.RecordId, t.Tag.Name }).ToListAsync(ct)).ToLookup(t => t.RecordId, t => t.Name);
        // Of a member's own fields only the circles they are in, as their record gives them.
        var fields = await _db.CustomFieldDefinitions.AsNoTracking().Where(f => f.OrganizationId == org && (f.EntityType != RecordTypes.Member || f.Key == ClubCircleService.DefaultField))
            .ToDictionaryAsync(f => f.Id, f => f.Label, ct);
        var values = (await _db.CustomFieldEntries.AsNoTracking().Where(e => e.OrganizationId == org && e.TextValue != null).Select(e => new { e.RecordId, e.FieldId, e.TextValue }).ToListAsync(ct))
            .Where(e => fields.ContainsKey(e.FieldId)).ToLookup(e => e.RecordId);
        SearchField[] Own(Guid id) => [new("tags", Say([.. tags[id]]), 0.75), .. values[id].GroupBy(e => e.FieldId).Select(f => new SearchField(fields[f.Key], Say(f.Select(e => e.TextValue).ToArray()), 0.6))];

        foreach (var c in companies)
            Add(LookKinds.Company, c.Id, c.Name, Say(c.Location, c.Industry), c.CreatedAtUtc,
                [new("name", c.Name, 1), new("website", c.Domain, 0.9), new("place", c.Location, 0.75), new("industry", c.Industry, 0.75), new("about", c.Description, 0.6), .. Own(c.Id)]);
        foreach (var c in contacts.Where(c => !c.IsArchived))
        {
            var (company, town) = (NameOf(companyNames, c.CompanyId), NameOf(towns, c.CompanyId));
            Add(LookKinds.Contact, c.Id, c.Name, Say(c.JobTitle, company, town), c.CreatedAtUtc,
                [new("name", c.Name, 1), new("company", company, 0.9), new("email", c.Email, 0.9), new("job", c.JobTitle, 0.75), new("city", town, 0.5), new("about", c.About, 0.6), .. Own(c.Id)], [c.Phone], sameAs: c.ConvertedFromLeadId);
        }
        foreach (var l in leads)
        {
            var (company, town) = (NameOf(companyNames, l.CompanyId), NameOf(towns, l.CompanyId));
            // Few leads have a town of their own. The others are where their company is.
            Add(LookKinds.Lead, l.Id, l.Name, Say(company, string.IsNullOrWhiteSpace(l.City) ? town : l.City, l.Status, l.With == null ? "nobody has taken it" : $"with {l.With}"), l.CreatedAtUtc,
                [new("name", l.Name, 1), new("company", company, 0.9), new("contact person", l.ContactPersonName, 0.9), new("email", l.Email, 0.9), new("email", l.ContactPersonEmail, 0.9), new("job", l.JobTitle, 0.75),
                    new("city", l.City, 0.75), new("city", string.IsNullOrWhiteSpace(l.City) ? town : null, 0.5), new("source", l.Source, 0.5), new("message", l.Description, 0.6), .. Own(l.Id)], [l.Phone, l.ContactPersonPhone]);
            written.Add((l.Id, null, null, l.Description));
        }
        foreach (var d in deals)
        {
            var (company, contact) = (NameOf(companyNames, d.CompanyId), NameOf(contactNames, d.ContactId));
            Add(LookKinds.Deal, d.Id, d.Name, Say(company, contact, LookText.Money(d.Amount, string.IsNullOrWhiteSpace(d.Currency) ? currency : d.Currency), d.IsWon switch { true => "won", false => "lost", _ => d.Stage }), d.CreatedAtUtc,
                [new("name", d.Name, 1), new("company", company, 0.9), new("contact", contact, 0.9), new("about", d.Description, 0.6), .. Own(d.Id)], amount: d.Amount, deal: d.Id);
        }

        // The app's own updates would only repeat names, and an entry on no record is what a deleted one left behind, perhaps a private deal.
        var booked = await _db.MeetingBookings.AsNoTracking().Where(m => m.OrganizationId == org).ToDictionaryAsync(m => m.Id, m => new { m.Status, m.BookingId }, ct);
        foreach (var a in await _db.Activities.AsNoTracking().Where(a => a.OrganizationId == org && a.Type != "system" && (a.LeadId != null || a.ContactId != null || a.DealId != null))
            .Select(a => new { a.Id, a.Type, a.Subject, Body = a.Body!.Length > Long ? a.Body.Substring(0, Long) : a.Body, a.LeadId, a.ContactId, a.DealId, a.IsPrivate, a.Participants, a.Outcome, a.Direction, a.OccurredAtUtc, Who = a.User.Name }).ToListAsync(ct))
        {
            var under = Under(a.Id, a.DealId, a.IsPrivate);
            var (lead, contact, deal) = (NameOf(leadNames, a.LeadId), NameOf(contactNames, a.ContactId ?? (a.DealId is Guid of ? dealContacts.GetValueOrDefault(of) : null)), NameOf(dealNames, a.DealId));
            var by = AssistantTimeline.IsReply(a.Type, a.Direction) || booked.ContainsKey(a.Id) ? "from them" : ActivityFacts.HasDirection(a.Type) && a.Direction == null ? $"entered by {a.Who}, direction not known" : $"by {a.Who}";
            // A request answered before its text was put right still says that it waits.
            var request = booked.GetValueOrDefault(a.Id);
            var text = request?.Status is not (null or MeetingBookingStatuses.Requested) ? MeetingBookingService.Answered(a.Body) : a.Body;
            Add(LookKinds.OfActivity(a.Type)!, a.Id, string.IsNullOrWhiteSpace(a.Subject) ? LookText.Words(a.Type) : a.Subject, Say(lead, contact, deal, a.Type == "meeting" ? $"at {LookText.Time(a.OccurredAtUtc, zone)}" : null, by, a.Type == "email" ? LookText.Clip(a.Body, FirstWords) : null), a.OccurredAtUtc,
                [new("subject", a.Subject, 0.75), new("on", lead, 0.9), new("on", contact, 0.9), new("on", deal, 0.9), new("text", text, 0.6), new("with", a.Participants, 0.75), new("outcome", LookText.Words(a.Outcome), 0.6)], deal: under);
            // Of a request from the website the app wrote all but the message, and an e-mail that went out has our words and not theirs.
            if (request != null) written.Add((a.Id, under, null, MeetingBookingService.MessageIn(a.Body, request.BookingId)));
            else if (a.Type != "email" || a.Direction != ActivityFacts.Outbound) written.Add((a.Id, under, a.Subject, a.Body));
        }
        foreach (var t in await _db.TaskItems.AsNoTracking().Where(t => t.OrganizationId == org)
            .Select(t => new { t.Id, t.Title, t.LeadId, t.ContactId, t.DealId, t.IsPrivate, t.Completed, t.Status, t.DueDateUtc, To = t.Assignee!.Name }).ToListAsync(ct))
        {
            var (lead, contact, deal) = (NameOf(leadNames, t.LeadId), NameOf(contactNames, t.ContactId), NameOf(dealNames, t.DealId));
            Add(LookKinds.Task, t.Id, t.Title, Say([lead, contact, deal, .. t.Completed ? ["done"] : t.Status == TaskStatus.Cancelled ? ["cancelled"] : new[] { t.DueDateUtc == null ? "without a day" : null, $"given to {t.To ?? "nobody"}" }]), t.DueDateUtc,
                [new("title", t.Title, 0.85), new("on", lead, 0.9), new("on", contact, 0.9), new("on", deal, 0.9)], deal: Under(t.Id, t.DealId, t.IsPrivate));
        }
        // A contract is on the deal it names, for as long as that one is there, or, where it names none, on the one its lead became.
        foreach (var c in await _db.Contracts.AsNoTracking().Where(c => c.OrganizationId == org)
            .Select(c => new
            {
                c.Id, c.Title, c.CounterpartyName, c.CounterpartyEmail, c.IsPrivate,
                DealId = c.DealId != null
                    ? _db.Deals.Where(d => d.Id == c.DealId).Select(d => (Guid?)d.Id).FirstOrDefault()
                    : _db.Leads.Where(l => l.Id == c.LeadId).Select(l => l.ConvertedToDealId).FirstOrDefault(),
                Days = new ContractDays(null, c.Status, c.CreatedAtUtc, c.SentAtUtc, null, c.ClientSignedAtUtc, c.CounterSignedAtUtc, c.UpdatedAtUtc),
            }).ToListAsync(ct))
        {
            var days = c.Days;
            // The day it went out stands in brackets, where it does not say that the contract waits.
            var stands = days.Status == ContractStatuses.Draft ? "draft"
                : $"{LookText.Words(days.Status)!.ToLowerInvariant()} on {LookText.Day(days.Since, zone)}{(days.Status != ContractStatuses.Sent && days.SentAtUtc is DateTime sent ? $" (sent on {LookText.Day(sent, zone)})" : null)}";
            Add(LookKinds.Contract, c.Id, c.Title, Say(c.CounterpartyName, stands), days.CreatedAtUtc,
                [new("title", c.Title, 0.85), new("with", c.CounterpartyName, 0.9), new("email", c.CounterpartyEmail, 0.9)], deal: Under(c.Id, c.DealId, c.IsPrivate));
        }

        foreach (var m in await _db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == org && m.ErasedAtUtc == null)
            .Select(m => new { m.Id, m.FirstName, m.LastName, m.Email, m.Phone, m.Tier, m.Status, m.JoinedAtUtc }).ToListAsync(ct))
        {
            var name = LookText.Join(" ", m.FirstName, m.LastName);
            Add(LookKinds.Member, m.Id, name, Say(m.Tier, LookText.Words(m.Status)), m.JoinedAtUtc, [new("name", name, 1), new("", m.Email, 0.9), new("tier", m.Tier, 0.5), .. Own(m.Id)], [m.Phone]);
        }
        foreach (var a in await _db.ClubApplications.AsNoTracking().Where(a => a.OrganizationId == org)
            .Select(a => new { a.Id, a.FirstName, a.LastName, a.Email, a.Phone, a.RequestedTier, a.Status, a.Occupation, a.ReferredByName, a.ReasonForJoining, a.SubmittedAtUtc }).ToListAsync(ct))
        {
            var name = LookText.Join(" ", a.FirstName, a.LastName);
            Add(LookKinds.Applicant, a.Id, name, Say(a.RequestedTier, LookText.Words(a.Status)), a.SubmittedAtUtc,
                [new("name", name, 1), new("", a.Email, 0.9), new("job", a.Occupation, 0.75), new("introduced by", a.ReferredByName, 0.75), new("reason", a.ReasonForJoining, 0.6)], [a.Phone]);
        }
        const string onTheList = "on the guest list", waits = "on the waiting list";
        var guests = (await _db.ClubEventRegistrations.AsNoTracking().Where(r => r.OrganizationId == org && r.MemberId == null && r.Status != RegistrationStatuses.Cancelled)
            .Select(r => new { r.EventId, r.Name, Waits = r.Status == RegistrationStatuses.Waitlisted }).ToListAsync(ct)).ToLookup(r => r.EventId, r => new SearchField(r.Waits ? waits : onTheList, r.Name, 0.9));
        foreach (var e in await _db.ClubEvents.AsNoTracking().Where(e => e.OrganizationId == org).Select(e => new { e.Id, e.Name, e.Location, e.Description, e.Status, e.StartAtUtc }).ToListAsync(ct))
            Add(LookKinds.Event, e.Id, e.Name, Say(e.Location, LookText.Words(e.Status)), e.StartAtUtc, [new("name", e.Name, 0.95), new("place", e.Location, 0.75), new("about", e.Description, 0.6), .. guests[e.Id]]);
        var invited = (await _db.ClubPrivateEventGuests.AsNoTracking().Where(g => g.OrganizationId == org && g.MemberId == null)
            .Select(g => new { g.PrivateEventId, g.Name }).ToListAsync(ct)).ToLookup(g => g.PrivateEventId, g => new SearchField(onTheList, g.Name, 0.9));
        foreach (var e in await _db.ClubPrivateEvents.AsNoTracking().Where(e => e.OrganizationId == org).Select(e => new { e.Id, e.Title, e.CompanyId, e.ContactId, e.Status, e.StartAtUtc }).ToListAsync(ct))
        {
            var (company, contact) = (NameOf(companyNames, e.CompanyId), NameOf(contactNames, e.ContactId));
            Add(LookKinds.PrivateEvent, e.Id, e.Title, Say(company, contact, LookText.Words(e.Status)), e.StartAtUtc, [new("title", e.Title, 0.95), new("company", company, 0.9), new("contact", contact, 0.9), .. invited[e.Id]]);
        }
        var since = DateTime.UtcNow.AddDays(-DaysBack);
        foreach (var b in await _db.ClubReservations.AsNoTracking().Where(b => b.OrganizationId == org && b.StartAtUtc > since)
            .Select(b => new { b.Id, b.MemberName, b.ResourceName, b.Status, b.StartAtUtc }).ToListAsync(ct))
            Add(LookKinds.Booking, b.Id, b.MemberName, Say(b.ResourceName, LookText.Words(b.Status)), b.StartAtUtc, [new("name", b.MemberName, 1), new("space", b.ResourceName, 0.75)]);
        foreach (var s in await _db.ClubResources.AsNoTracking().Where(s => s.OrganizationId == org).Select(s => new { s.Id, s.Name, s.Kind, s.Description, s.Active }).ToListAsync(ct))
            Add(LookKinds.Space, s.Id, s.Name, Say(s.Kind, s.Active ? null : "not in use"), null, [new("name", s.Name, 1), new("type", s.Kind, 0.75), new("about", s.Description, 0.6)]);

        var addresses = await _db.OrganizationMembers.AsNoTracking().Where(m => m.OrganizationId == org && m.User.Email != "").Select(m => new { m.UserId, m.User.Email })
            .ToDictionaryAsync(m => m.UserId.ToString(), m => m.Email, ct);
        foreach (var p in await _workspace.PeopleAsync(org, ct))
            foreach (var address in new[] { null, addresses.GetValueOrDefault(p.Id.ToString()) }.Distinct())
                Add(LookKinds.Colleague, p.Id, p.Name, Say(p.Email, p.Team), null, [new("name", p.Name, 1), new("team", p.Team, 0.75), new("", address, 0.9)]);
        // Without a kind and a day, because a word that names one of them fits all that have it.
        var texts = new Lazy<SearchIndex>(() => new SearchIndex(written
            .Select(w => new SearchRecord("", w.Id.ToString(), "", null, Array.FindAll([new SearchField("subject", w.Subject, 0.75), new SearchField("text", w.Text, 0.6)], f => !string.IsNullOrWhiteSpace(f.Text)), Under: w.Deal?.ToString())).ToList()));
        return new SearchCopy(new SearchIndex(records), texts, deals.Where(d => !d.IsPrivate).Select(d => d.Id.ToString()).ToHashSet(), addresses, left);
    }
}
