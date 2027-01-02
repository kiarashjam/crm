using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What people see in Claude. Its side sends exactly these filters and reads exactly these fields. If one is renamed
/// or removed here, answers in Claude fail, or lose something without anybody noticing. So tell its side first (it
/// ships from another repository), and then change this list.
/// </summary>
public class HubFieldsTests
{
    private const string Lead = "id name email phone language source country city jobTitle description companyId companyName assignedToUserId assignedToName status leadStatusId kind pipelineState isConverted "
        + "convertedToContactId firstResponseAtUtc establishmentType addressLine postalCode website contactPersonName contactPersonRole contactPersonEmail contactPersonPhone version";
    private const string Deal = "name value amount currency isWon stage dealStageId dealStageName pipelineId pipelineName companyId companyName contactId contactName assigneeId assigneeName "
        + "expectedCloseDateUtc closedAtUtc closedReason closedReasonCategory isPrivate version";
    private const string Contact = "name email phone jobTitle companyId companyName doNotContact convertedFromLeadId version";
    private const string Activity = "id type subject body occurredAtUtc createdByUserId createdByName";
    private const string Task = "id title dueDateUtc status completed priority recurrence assigneeId assigneeName leadId leadName dealId dealName contactId contactName";

    [Fact]
    public async Task Every_filter_and_field_that_Claudes_side_uses_is_still_there()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, me) = await SignInAsync(app, "owner@example.com");
        var club = await CreateAsync(app, me, "Lake Club");
        owner.In(club);
        var (now, noon, member, company) = (DateTime.UtcNow, WorkspaceToday.AddHours(12), Guid.NewGuid(), Guid.NewGuid());
        var missing = new List<string>();

        // What is sent has to come back: a field with another name here would be dropped without a word.
        async Task<string> Sends(string path, object body)
        {
            using var answer = await ClaudeDoor.JsonAsync(await owner.PostAsync(path, Body(body)));
            foreach (var sent in JsonSerializer.SerializeToElement(body, Json).EnumerateObject())
                if (!answer.RootElement.TryGetProperty(sent.Name, out var kept) || kept.ValueKind == JsonValueKind.Null) missing.Add($"{path}: {sent.Name}, which was sent");
            return answer.RootElement.GetProperty("id").GetString()!;
        }

        var lead = await Sends("/api/leads", new { name = "Nora Keller", email = "nora@example.com", status = "New" });
        var contact = await Sends("/api/contacts", new { name = "Nora Keller", email = "nora.keller@example.com" });
        var deal = await Sends("/api/deals", new { name = "Nora's membership", amount = 25000, currency = "CHF", expectedCloseDateUtc = WorkspaceToday.AddDays(1) });
        await Sends("/api/activities", new { type = "call", body = "Wants to visit.", occurredAtUtc = now.AddDays(-1), durationMinutes = 15, leadId = lead });
        await Sends("/api/activities", new { type = "meeting", body = "Came to visit.", dealId = deal });
        await Sends("/api/activities", new { type = "note", body = "Likes the lake.", contactId = contact });
        var task = await Sends("/api/tasks", new { title = "Call Nora", description = "About the visit", dueDateUtc = now.AddDays(-2), assigneeId = me, leadId = lead });
        await Sends("/api/tasks", new { title = "Send the offer", dueDateUtc = now.AddDays(1), dealId = deal });
        await Sends("/api/tasks", new { title = "Send a card", dueDateUtc = now.AddDays(1), contactId = contact });
        await app.ChangeAsync(db =>
        {
            Deal Of(string name, DateTime? closes, bool? won = null) => new()
            {
                Id = Guid.NewGuid(), UserId = me, OrganizationId = club, AssigneeId = me, Name = name, Value = "4000", Currency = "CHF", CreatedAtUtc = now.AddHours(-1),
                ExpectedCloseDateUtc = closes, IsWon = won, ClosedAtUtc = won == null ? null : now.AddMinutes(-1),
            };
            db.Deals.AddRange(Of("Late", now.AddDays(-40)), Of("Without a day", null), Of("Won", null, true), Of("Lost", null, false));
            db.Companies.Add(new Company { Id = company, UserId = me, OrganizationId = club, Name = "Nora Hotels", CreatedAtUtc = now });
            db.ClubMembers.Add(new ClubMember
            {
                Id = member, OrganizationId = club, OwnerUserId = me, FirstName = "Nora", LastName = "Meier", Email = "nora.meier@example.com", Tier = "Gold", Status = "Active",
                JoinedAtUtc = noon.AddDays(3).AddYears(-5), RenewsAtUtc = now.AddDays(10),
            });
            foreach (var start in new[] { noon, now.AddDays(3) })
                db.ClubReservations.Add(new ClubReservation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, MemberId = member, MemberName = "Nora Meier", ResourceId = Guid.NewGuid(), ResourceName = "Salon", PartySize = 4,
                    StartAtUtc = start, EndAtUtc = start.AddHours(1), Status = ReservationStatuses.Confirmed, CreatedAtUtc = now, UpdatedAtUtc = now,
                });
            db.ClubEvents.Add(new ClubEvent
            {
                Id = Guid.NewGuid(), OrganizationId = club, Name = "Gala", Status = ClubEventStatuses.Published, Capacity = 40, StartAtUtc = now.AddDays(3), EndAtUtc = now.AddDays(4), CreatedAtUtc = now, UpdatedAtUtc = now,
            });
            db.ClubApplications.Add(new ClubApplication
            {
                Id = Guid.NewGuid(), OrganizationId = club, FirstName = "Theo", LastName = "Kim", Email = "theo@example.com", RequestedTier = "Gold", Status = ApplicationStatuses.Submitted, SubmittedAtUtc = now,
            });
        });

        var addresses = app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items.SelectMany(group => group.Items).ToList();
        async Task Reads(string path, string within, string fields)
        {
            var (address, query) = path.Split('?') is [var before, var after] ? (before, after) : (path, "");
            var filters = addresses.Where(a => a.HttpMethod == "GET" && $"/{a.RelativePath}".Equals(address, StringComparison.OrdinalIgnoreCase)).SelectMany(a => a.ParameterDescriptions).Select(p => p.Name);
            missing.AddRange(query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=')[0]).Except(filters, StringComparer.OrdinalIgnoreCase).Select(name => $"{address}: the filter {name}"));
            using var answer = await ClaudeDoor.JsonAsync(await owner.GetAsync(path));
            missing.AddRange(fields.Split(' ').Select(field => within + field).Where(field => !Has(answer.RootElement, field)).Select(field => $"{address}: {field}"));
        }

        var period = $"from={now.AddDays(-5):yyyy-MM-ddTHH:mm:ssZ}&to={now.AddDays(5):yyyy-MM-ddTHH:mm:ssZ}";
        await Reads($"/api/leads/{lead}", "", Lead);
        await Reads($"/api/deals/{deal}", "", Deal);
        await Reads($"/api/contacts/{contact}", "", Contact);
        await Reads($"/api/companies/{company}", "", "name domain website location industry size version");
        foreach (var record in new[] { $"lead/{lead}", $"deal/{deal}", $"contact/{contact}" }) await Reads($"/api/activities/{record}", "", Activity);
        await Reads($"/api/calendar?{period}&scope=team", "", "truncated entries.kind entries.id entries.title entries.startUtc entries.endUtc entries.day entries.link entries.status entries.detail entries.who entries.ownerId entries.madeBy");
        await Reads("/api/tasks?search=Nora&scope=all&pageSize=100", "items.", Task);
        await Reads($"/api/tasks/{task}", "", Task);
        await Reads("/api/agent/brief", "now.", "timeZone sections.key sections.title sections.count sections.lines.text sections.lines.link");
        await Reads($"/api/reporting/summary?{period}&scope=org&tz=Europe/Zurich", "", "headlineCurrency winRate averageSalesCycleDays weighted.currency weighted.value weighted.missing activities.total activities.byType.key activities.byType.count");
        foreach (var deals in new[] { "open.", "created.", "won.", "lost." })
            await Reads("/api/reporting/summary", deals, "count byCurrency.currency byCurrency.value byCurrency.unreadable");
        await Reads("/api/reporting/summary", "byOwner.", "ownerName currency openCount openValue wonCount wonValue lostCount");
        await Reads("/api/reporting/summary", "leads.", "active created converted bySource.key bySource.count createdSeries.start createdSeries.count");
        await Reads("/api/reporting/forecast?months=3&scope=org", "", "overdue.count noCloseDate.count");
        await Reads("/api/reporting/forecast", "rows.", "month currency count value weighted missing wonCount wonValue");

        // What is set up in the workspace.
        await Sends("/api/products", new { name = "Boat place", sku = "B-1", unitPrice = 900, currency = "CHF" });
        await Sends("/api/sequences", new { name = "Outreach", description = "For new leads", status = "active", steps = new[] { new { order = 1, type = "email", dayOffset = 2, subject = "Hello", taskTitle = "Call them" } } });
        var often = new { type = "create_task", config = new { title = "Call them back" } };
        await Sends("/api/automations", new { name = "Welcome", trigger = "lead.created", actions = new[] { new { type = "branch", condition = new { conditions = new[] { new { field = "source", op = "is", value = "Website" } } }, then = new[] { often }, @else = new[] { often } } } });
        await owner.GetAsync("/api/catalog");
        await app.ChangeAsync(db => db.ClubCatalogItems.Add(new ClubCatalogItem { Id = Guid.NewGuid(), OrganizationId = club, Kind = CatalogKinds.Product, Name = "Massage", Category = "Spa", Description = "An hour", Price = 120, Currency = "CHF", CreatedAtUtc = now }));
        await app.ChangeAsync(db => db.Campaigns.Add(new Campaign { Id = Guid.NewGuid(), OrganizationId = club, Name = "Winter", Subject = "Hello", Status = CampaignStatuses.Sent, SentAtUtc = now, CreatedAtUtc = now }));
        await Reads("/api/catalog", "", "name kind category description price currency vatRate cadence initiationFee benefits isActive");
        await Reads("/api/products", "", "name sku unitPrice currency");
        await Reads("/api/email-templates", "templates.", "name category description versions.language versions.subject versions.body");
        await Reads("/api/sequences", "", "name description status steps.order steps.type steps.dayOffset steps.subject steps.taskTitle");
        await Reads("/api/automations", "", "name enabled trigger actions.type actions.config actions.then actions.else runCount activeRuns failedRuns");
        await Reads("/api/campaigns", "", "name channel category subject status createdAtUtc scheduledAtUtc sentAtUtc recipientCount totals.delivered totals.opened totals.bounced totals.failed");

        missing.Should().BeEmpty();
    }

    [Fact]
    public async Task Every_field_of_the_door_itself_is_still_there()
    {
        await using var team = await ClubTeam.OpenAsync();
        var missing = new List<string>();
        void Reads(string step, JsonDocument answer, string fields) => missing.AddRange(fields.Split(' ').Where(field => !Has(answer.RootElement, field)).Select(field => $"{step}: {field}"));

        using var connected = await ClaudeDoor.JsonAsync(await team.App.TradeAsync(await team.Rep.CodeAsync(team.Org)));
        Reads("connect", connected, "access account.id account.email account.name keys.key keys.place.id keys.place.name");
        var key = ClaudeDoor.KeysIn(connected).Single().Value;
        using var session = await ClaudeDoor.JsonAsync(await team.App.OpenAsync(key));
        Reads("session", session, "token expiresAt account.id account.email account.name places.id places.name places.open");
        (await team.App.EndAsync(key)).StatusCode.Should().Be(HttpStatusCode.NoContent);

        missing.Should().BeEmpty();
    }

    [Fact]
    public async Task Every_field_of_the_club_the_news_and_the_figures_is_still_there()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await LookWorld.ClubAsync(app);
        var missing = new List<string>();

        foreach (var (address, question, fields) in await LookWorld.FillAsync(app, owner, club))
        {
            using var answer = await ClaudeDoor.JsonAsync(await owner.PostAsync(address, Body(question)));
            missing.AddRange(fields.Split(' ').Where(field => !Has(answer.RootElement, field)).Select(field => $"{address} {JsonSerializer.Serialize(question)}: {field}"));
        }

        missing.Should().BeEmpty();
    }

    /// <summary>
    /// A name can stay while its word changes. These are the words that Claude's side sends as a filter or
    /// compares with. The CRM takes one it does not know without a complaint: the answer is only another one.
    /// </summary>
    [Fact]
    public async Task Every_word_that_Claudes_side_uses_still_means_the_same()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, me) = await SignInAsync(app, "owner@example.com");
        var (_, colleague) = await SignInAsync(app, "colleague@example.com");
        var club = await CreateAsync(app, me, "Lake Club");
        await AddMemberAsync(app, club, colleague, OrgMemberRole.Member);
        owner.In(club);
        var (now, noon, member) = (DateTime.UtcNow, WorkspaceToday.AddHours(12), Guid.NewGuid());
        await app.ChangeAsync(db =>
        {
            // By name, the other way round than by age.
            Lead Of(string name, int daysAgo, bool converted = false) => new()
            {
                Id = Guid.NewGuid(), UserId = me, OrganizationId = club, Name = name, Status = "New", IsConverted = converted, CreatedAtUtc = now.AddDays(-daysAgo),
                PipelineState = $"{{\"meetingDate\":\"{WorkspaceToday.AddDays(2):yyyy-MM-dd}\"}}",
            };
            db.Leads.AddRange(Of("Zoe, the older", 3), Of("Anna, the newer", 1), Of("Ben, converted", 2, converted: true));
            foreach (var (title, whose, due) in new[] { ("Soon", colleague, now.AddDays(1)), ("Late", colleague, now.AddDays(-2)), ("Mine", me, now.AddDays(-2)) })
                db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), UserId = whose, AssigneeId = whose, OrganizationId = club, Title = title, DueDateUtc = due, CreatedAtUtc = now });
            // One thing for each part of the brief.
            db.Deals.Add(new Deal { Id = Guid.NewGuid(), UserId = me, AssigneeId = me, OrganizationId = club, Name = "Quiet", Value = "4000", CreatedAtUtc = now.AddDays(-300) });
            db.ClubMembers.Add(new ClubMember { Id = member, OrganizationId = club, OwnerUserId = me, FirstName = "Nora", LastName = "Meier", Tier = "Gold", Status = "Active", RenewsAtUtc = now.AddDays(5) });
            db.ClubCharges.Add(new ClubCharge
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = member, MemberName = "Nora Meier", Description = "Dues", Amount = 100, PostedAtUtc = now.AddDays(-30), DueAtUtc = now.AddDays(-5), CreatedAtUtc = now,
            });
            db.ClubReservations.Add(new ClubReservation
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = member, MemberName = "Nora Meier", ResourceId = Guid.NewGuid(), ResourceName = "Salon", PartySize = 4,
                StartAtUtc = noon, EndAtUtc = noon.AddHours(1), Status = ReservationStatuses.Confirmed, CreatedAtUtc = now, UpdatedAtUtc = now,
            });
            db.ClubEvents.Add(new ClubEvent
            {
                Id = Guid.NewGuid(), OrganizationId = club, Name = "Gala", Status = ClubEventStatuses.Published, Capacity = 40, StartAtUtc = noon, EndAtUtc = noon.AddHours(4), CreatedAtUtc = now, UpdatedAtUtc = now,
            });
        });

        async Task<List<JsonElement>> List(string path, params string[] within)
        {
            using var answer = await ClaudeDoor.JsonAsync(await owner.GetAsync(path));
            return within.Aggregate(answer.RootElement, (element, name) => element.GetProperty(name)).Clone().EnumerateArray().ToList();
        }
        static IEnumerable<string?> Each(List<JsonElement> list, string field) => list.Select(entry => entry.GetProperty(field).GetString());
        Task<List<JsonElement>> Calendar(string scope) => List($"/api/calendar?from={now.AddDays(-5):yyyy-MM-ddTHH:mm:ssZ}&to={now.AddDays(5):yyyy-MM-ddTHH:mm:ssZ}&scope={scope}", "entries");

        using var all = new FluentAssertions.Execution.AssertionScope();
        var team = await Calendar("team");
        Each(team, "title").Should().Contain("Soon");
        Each(await Calendar("mine"), "title").Should().NotContain("Soon");
        Each(await List("/api/tasks?search=Late&scope=all&pageSize=100", "items"), "title").Should().Equal("Late");
        Each(team.Where(entry => entry.GetProperty("kind").GetString() == "lead_meeting").ToList(), "title").Should().Contain("Meeting with Anna, the newer");
        Each(team, "startUtc").Should().OnlyContain(moment => moment!.EndsWith('Z'), "Claude's side reads a moment only in UTC");
        // It reads these parts out, except "owing". One with another name it only counts.
        Each(await List("/api/agent/brief", "now", "sections"), "key").Should().BeEquivalentTo("tasks", "stale_deals", "owing", "arrivals", "events", "renewals");
    }

    [Fact]
    public async Task Every_field_of_a_record_the_search_and_the_history_is_still_there()
    {
        // Two colleagues with one name: Claude's side tells them apart by what stands beside it, and takes what has an "@" for an address.
        await using var world = await FindWorld.OpenAsync((w, db) => db.Users.Single(u => u.Id == w.Vera.Id).Name = "Anna Meier");
        var anna = world.Anna.Client;
        (await anna.PutAsync($"/api/leads/{world.Ids["lead"]}", Body(new { name = "Käthi Keller", email = "kaethi@example.com", city = "Lausanne" }))).EnsureSuccessStatusCode();
        var missing = new List<string>();
        async Task Reads(string what, Task<HttpResponseMessage> asked, string fields)
        {
            var answer = await FindWorld.ReadAsync(await asked);
            missing.AddRange(fields.Split(' ').Where(field => !Has(answer, field)).Select(field => $"{what}: {field}"));
        }

        await Reads("record", anna.GetAsync($"/api/assistant/look/record/lead/{world.Ids["lead"]}"), "kind id title state version emails phones facts.step facts.nextStep facts.owner strangers.message "
            + "related.kind related.id related.title related.detail related.date moreRelated history.when history.what history.who history.text history.fromOutside history.kind history.id history.direction moreHistory facts.lastContact");
        await Reads("a deal", anna.GetAsync($"/api/assistant/look/record/deal/{world.Ids["deal"]}"), "facts.stage facts.nextStage facts.lastContact");
        await world.App.ChangeAsync(db => db.Deals.Single(d => d.Id == world.Ids["deal"]).CompanyId = null);
        await Reads("a deal without a company", anna.GetAsync($"/api/assistant/look/record/deal/{world.Ids["deal"]}"), "facts.contactsCompany");
        foreach (var (status, field) in new[] { (ContractStatuses.Declined, "declinedOn"), (ContractStatuses.Voided, "voidedOn") })
        {
            await world.App.ChangeAsync(db => (db.Contracts.Single(c => c.Id == world.Ids["contract"]).Status, db.Contracts.Single(c => c.Id == world.Ids["contract"]).ClosedReason) = (status, FindWorld.Secret));
            await Reads("a contract that is over", anna.GetAsync($"/api/assistant/look/record/contract/{world.Ids["contract"]}"), $"facts.{field} facts.reasonWritten");
        }
        await Reads("a company", anna.GetAsync($"/api/assistant/look/record/company/{world.Ids["company"]}"), "facts.people.contactId facts.people.name facts.people.jobTitle facts.people.email facts.people.phone");
        await Reads("a member", anna.GetAsync($"/api/assistant/look/record/member/{world.Ids["member"]}"), "facts.tier facts.joined facts.renews facts.onlyInTheApp facts.lastVisit "
            + "facts.nextBooking.bookingId facts.nextBooking.space facts.nextBooking.starts facts.nextBooking.people facts.nextBooking.state facts.nextEvents.eventId facts.nextEvents.name facts.nextEvents.starts facts.nextEvents.state");
        await world.App.ChangeAsync(db => db.ClubApplications.Single(a => a.Id == world.Ids["applicant"]).Status = ApplicationStatuses.Submitted);
        await Reads("an applicant", anna.GetAsync($"/api/assistant/look/record/applicant/{world.Ids["applicant"]}"), "emails facts.tier facts.applied facts.waitingDays version");
        await Reads("a step of an application", anna.PostAsync($"/api/assistant/applications/{world.Ids["applicant"]}/step", Body(new { state = "under review", note = "Called" })), "state");
        await Reads("people", anna.GetAsync("/api/assistant/look/people"), "items.id items.name items.team items.mayGetWork items.role items.mayDo items.mayRunFrontDesk items.mayManageMembers "
            + "items.mayDelete items.seesAllDeals items.email");
        await Reads("choices", anna.GetAsync("/api/assistant/look/choices"), "leadStatuses leadSources leadLossReasons.id leadLossReasons.name leadLossReasons.whose dealLossReasons.id dealLossReasons.name "
            + "trackerSteps.name trackerSteps.questions.field trackerSteps.questions.dayField trackerSteps.questions.choices.id trackerSteps.questions.choices.name pipelines.id pipelines.name "
            + "pipelines.stages.id pipelines.stages.name pipelines.stages.won pipelines.stages.lost tags tiers currencies spaces.id spaces.name spaces.capacity spaces.deposit");
        await Reads("search", anna.PostAsync("/api/assistant/look/search", Body(new { words = new[] { "boat dock" } })),
            "found.kind found.id found.title found.detail found.date found.fit found.score found.matched found.quote counts.note words looked");
        await Reads("activity", anna.PostAsync("/api/assistant/look/activity", Body(new { })),
            "total page directionNotKnown items.when items.what items.who items.text items.fromOutside items.kind items.id items.on.kind items.on.id items.on.name items.direction");
        await Reads("activity by person", anna.PostAsync("/api/assistant/look/activity", Body(new { perPerson = true, words = new[] { "boat dock" } })), "total entries items.entries items.on.name items.text");
        await Reads("known", anna.PostAsync("/api/assistant/look/known", Body(new { people = new[] { new { name = "Käthi Keller", emails = new[] { "kaethi@example.com" }, phones = new[] { "1" } } }, kinds = new[] { "lead" } })),
            "known.kind known.id known.title known.detail known.state known.by looked");
        await Reads("changes", anna.PostAsync("/api/assistant/look/changes", Body(new { })),
            "total page items.when items.who items.action items.kind items.id items.title items.text items.fields.field items.fields.from items.fields.to");
        await Reads("changes of one kind", anna.PostAsync("/api/assistant/look/changes", Body(new { of = "deal" })), "total items.kind");
        await Reads("changes, each person once", anna.PostAsync("/api/assistant/look/changes", Body(new { perPerson = true })), "total entries items.entries");
        await Reads("a colleague", anna.GetAsync($"/api/assistant/look/record/colleague/{world.Vera.Id}"), "facts.role facts.mayDo facts.mayGetWork facts.email");
        var twins = await FindWorld.AskAsync(anna, "search", new { words = new[] { "Anna Meier" }, kinds = new[] { "colleague" } });
        twins.GetProperty("found").EnumerateArray().Select(hit => hit.GetProperty("detail").GetString()).Should().BeEquivalentTo("anna@example.com, Riviera", "vera@example.com");
        missing.Should().BeEmpty();
    }

    [Fact]
    public async Task Every_field_of_the_lists_of_work_is_still_there()
    {
        await using var team = await ClubTeam.OpenAsync();
        await team.App.ChangeAsync(db =>
        {
            var now = DateTime.UtcNow;
            var nora = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Nora Novak", Email = "nora@example.com", Status = "New", Description = "A table for ten", CreatedAtUtc = now };
            db.Leads.Add(nora);
            // Nobody has to be told to call Nora: a call to her is a task already.
            db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Ada Moser", Email = "ada@example.com", Status = "New", CreatedAtUtc = now });
            db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Ida Frei", Email = "ida@example.com", Status = "Connected", CreatedAtUtc = now.AddDays(-9), PipelineState = $$"""{"outreachStatus":"contacted","contactOutcome":"follow_up","meetingDate":"{{now.AddDays(-3):yyyy-MM-dd}}"}""" });
            db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Pia Rey", Email = "pia@example.com", Status = "Awaiting Signature", CreatedAtUtc = now, PipelineState = """{"contractStatus":"yes"}""" });
            db.Deals.Add(new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Nora's membership", CreatedAtUtc = now });
            var hotels = new Company { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Nora Hotels", CreatedAtUtc = now };
            db.Companies.Add(hotels);
            db.Contacts.Add(new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Nora Novak", Email = "nora@example.com", CompanyId = hotels.Id, CreatedAtUtc = now });
            foreach (var won in new bool?[] { null, true })
                db.Deals.Add(new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Hotel membership", CompanyId = hotels.Id, IsWon = won, CreatedAtUtc = now });
            db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Title = "Call Nora", LeadId = nora.Id, CreatedAtUtc = now });
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, LeadId = nora.Id, Type = "email", Direction = "inbound", Subject = "Re: Welcome", OccurredAtUtc = now, CreatedAtUtc = now });
            db.MeetingBookings.Add(new MeetingBooking { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = nora.Id, BookingId = "1", Status = MeetingBookingStatuses.Requested, StartsAtUtc = now, CreatedAtUtc = now, UpdatedAtUtc = now });
            db.Contracts.Add(new Contract { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = nora.Id, Title = "Gold", CounterpartyName = "Nora Novak", CounterpartyEmail = "nora@example.com", Status = ContractStatuses.Sent, SentAtUtc = now, CreatedByUserId = team.OwnerId, CreatedAtUtc = now, UpdatedAtUtc = now });
            var sequence = new OutreachSequence { Id = Guid.NewGuid(), OrganizationId = team.Org, UserId = team.OwnerId, Name = "Outreach", Status = "active", CreatedAtUtc = now };
            db.OutreachSequences.Add(sequence);
            db.OutreachEnrollments.Add(new OutreachEnrollment { Id = Guid.NewGuid(), OrganizationId = team.Org, SequenceId = sequence.Id, TargetId = nora.Id, TargetName = "Nora Novak", EnrolledByUserId = team.OwnerId, EnrolledAtUtc = now });
        });
        var missing = new List<string>();
        async Task Reads(string what, object question, string fields)
        {
            var answer = await ClubTeam.LookAsync(team.Owner, what, question);
            missing.AddRange(fields.Split(' ').Where(field => !Has(answer, field)).Select(field => $"{what}: {field}"));
        }

        const string list = "total page state order otherStates note allHave groups.key groups.count groups.id groups.givenToNobody moreGroups monthOf items.id items.name items.company items.state items.owner items.lastContact items.lossReason";
        await Reads("deals", new { groupBy = "stage", take = 20 }, $"{list} givenToNobody quietAfter later groups.sum items.companyIs items.town items.madeBy sum withoutAmount items.contact items.amount items.currency items.stage items.pipeline items.closes items.closedOn "
            + "items.created items.inStageSince items.daysInStage items.movedBy items.quietSince");
        await Reads("leads", new { groupBy = "status", take = 20 }, $"{list} givenToNobody items.madeBy neverContacted groups.outcome items.town items.townIs items.phone items.email items.status items.step items.nextStep items.source items.came items.waitingDays items.aloneSince items.score items.doNotContact items.contract items.lastEntry items.strangers.message items.strangers.lastEntry");
        await Reads("leads", new { askedFor = new[] { "Welcome", "Willkommen" } }, "total note otherStates askedLongAgo items.askedIn.when items.askedIn.what items.askedIn.who items.askedIn.text items.askedIn.fromOutside items.askedIn.direction");
        await Reads("companies", new { groupBy = "town", take = 20 }, "total page note allHave groups.key groups.count items.id items.name items.industry items.town items.contact.id items.contact.name items.contact.jobTitle items.contact.phone items.contact.email items.contact.doNotContact "
            + "items.people items.open.count items.open.sum items.won.count items.won.sum items.lastContact");
        await Reads("work", new { what = "tasks" }, "total page who state items.id items.title items.status items.priority items.due items.late items.assignee items.madeBy items.phone items.lastContact items.lastEntry items.strangers items.doNotContact items.about.kind items.about.id "
            + "items.about.name items.repeats items.created items.finished");
        await Reads("work", new { what = "next_steps" }, "total page who givenToNobody groups.key groups.count items.id items.name items.company items.phone items.status items.step items.action items.because items.owner items.waitingDays "
            + "items.lastContact items.doNotContact");
        await Reads("work", new { what = "next_steps", calls = true }, "total page who order notListed groups.key groups.count items.id items.name items.company items.phone items.email items.why items.status items.owner items.lastContact items.lastEntry items.strangers againOverdue items.againDue");
        await Reads("work", new { what = "meeting_requests" }, "total page who answeredHere items.id items.leadId items.name items.phone items.email items.startsAt items.minutes items.how items.place items.past items.asked items.waitingDays items.owner");
        await Reads("work", new { what = "contracts_out" }, "total page who notListed items.id items.title items.person items.phone items.waitsFor items.since items.waitingDays items.declinedOn items.reasonWritten items.sent items.sentBy items.lastContact items.lastEntry items.strangers items.doNotContact items.amount items.currency items.leadId items.dealId items.owner "
            + "moreByTracker byTracker.id byTracker.name byTracker.phone byTracker.owner byTracker.since byTracker.days byTracker.doNotContact byTracker.draftHere byTracker.said");
        await Reads("work", new { what = "sequences" }, "total page who items.id items.name items.about.kind items.about.id items.about.name items.status items.step items.steps items.next items.startedBy");
        var welcome = new { type = "send_email", config = new { subject = "Welcome", body = "Good to meet you" } };
        (await team.Owner.PostAsync("/api/automations", Body(new { name = "Welcome", trigger = "lead.created", actions = new[] { welcome } }))).EnsureSuccessStatusCode();
        await team.App.ChangeAsync(db => db.Organizations.Single().OutboundWebhookUrl = "https://hooks.example.com");
        await Reads("effects", new { change = "new_lead", values = new { name = "Otto Oberli", email = "otto@example.com", status = "New" } },
            "statusBefore statusAfter rules.name rules.writesToPerson rules.steps.do rules.steps.what rules.steps.who rules.steps.whoId rules.steps.at rules.steps.only rules.steps.namesDay sendsEmail tells also.what also.who also.amount also.currency also.at");
        var clara = await LookWorld.IdAsync(team.Owner.PostAsync("/api/members", Body(new { firstName = "Clara", lastName = "Keller", email = "clara@example.com", tier = "Gold", status = "Active" })));
        await Reads("effects", new { change = "check_in", values = new { memberId = clara, venue = "Lounge", guestCount = 1 } }, "also.what also.who also.amount");
        (await team.Owner.PostAsync("/api/visits", Body(new { memberId = clara, venue = "Lounge", guestCount = 1 }))).EnsureSuccessStatusCode();
        await Reads("effects", new { change = "check_in_back", id = await team.App.Services.Read(db => db.ClubVisits.Single().Id) }, "statusBefore also.what also.who also.amount also.at");
        // By this one word Claude's side offers neither to open the deal nor to take the change back.
        var seat = Guid.NewGuid();
        await team.App.ChangeAsync(db => db.Deals.Add(new Deal { Id = seat, UserId = team.OwnerId, AssigneeId = team.RepId, OrganizationId = team.Org, Name = "Board seat", IsPrivate = true, CreatedAtUtc = DateTime.UtcNow }));
        var givenAway = await ClubTeam.LookAsync(team.Rep, "effects", new { change = "deal", id = seat, values = new { assigneeId = team.OwnerId } });
        givenAway.GetProperty("also").EnumerateArray().Select(a => a.GetProperty("what").GetString()).Should().Equal("out_of_sight");
        missing.Should().BeEmpty();
    }

    /// <summary>What a change sends has to come back: a field with another name here would be dropped without a word.</summary>
    [Fact]
    public async Task Every_field_that_a_change_of_the_sales_work_sends_is_still_there()
    {
        await using var team = await ClubTeam.OpenAsync();
        var (pipeline, stage, day, missing) = (Guid.NewGuid(), Guid.NewGuid(), "2099-05-04T00:00:00Z", new List<string>());
        await team.App.ChangeAsync(db =>
        {
            db.Pipelines.Add(new Pipeline { Id = pipeline, OrganizationId = team.Org, Name = "Memberships" });
            db.DealStages.AddRange(new DealStage { Id = stage, PipelineId = pipeline, Name = "Enquiry", DisplayOrder = 1 }, new DealStage { Id = Guid.NewGuid(), PipelineId = pipeline, Name = "Signed", DisplayOrder = 2, IsWon = true });
        });
        async Task<JsonElement> Sends(string address, object body, string alsoReads = "id", bool back = true)
        {
            var (method, path) = (address.Split(' ')[0], address.Split(' ')[1]);
            using var answer = await ClaudeDoor.JsonAsync(await team.Rep.SendAsync(new HttpRequestMessage(new HttpMethod(method), path) { Content = Body(body) }));
            var fields = (back ? JsonSerializer.SerializeToElement(body, Json).EnumerateObject().Select(sent => sent.Name) : []).Concat(alsoReads.Split(' '));
            missing.AddRange(fields.Where(field => !Has(answer.RootElement, field) || answer.RootElement.GetProperty(field.Split('.')[0]).ValueKind == JsonValueKind.Null).Select(field => $"{address}: {field}"));
            return answer.RootElement.Clone();
        }
        static string At(string place, JsonElement record) => $"PUT /api/{place}/{record.GetProperty("id")}";

        var company = await Sends("POST /api/companies", new { name = "Alpine Tours", domain = "alpine.example.com", industry = "Travel", size = "11-50", description = "Walks", website = "https://alpine.example.com", location = "Zug" }, "id version");
        await Sends(At("companies", company), new { location = "Baar", version = company.GetProperty("version") });
        var contact = await Sends("POST /api/contacts", new { name = "Nora Novak", email = "nora@example.com", phone = "+41 44 000 00 00", jobTitle = "Director", companyId = company.GetProperty("id"), description = "Sails" }, "id version");
        await Sends(At("contacts", contact), new { preferredContactMethod = "phone", doNotContact = true, version = contact.GetProperty("version") });
        var lead = await Sends("POST /api/leads", new { name = "Otto Oberli", email = "otto@example.com", phone = "1", status = "New", source = "Website", companyId = company.GetProperty("id"), description = "Sails", jobTitle = "Director", language = "de" }, "id version");
        lead = await Sends(At("leads", lead), new { pipelineState = "{\"outreachStatus\":\"contacted\"}", status = "New", version = lead.GetProperty("version") }, "isConverted");
        await Sends(At("leads", lead) + "/assign", new { assignedToUserId = team.OwnerId }, "assignedToName");
        await Sends("POST /api/assistant/leads/owners", new { groups = new[] { new { to = team.RepId, ids = new[] { lead.GetProperty("id").GetGuid() } } } }, "changed left before.to before.ids", back: false);
        var deal = await Sends("POST /api/deals", new { name = "Otto's membership", amount = 25000, currency = "CHF", pipelineId = pipeline, dealStageId = stage, companyId = company.GetProperty("id"), contactId = contact.GetProperty("id"), assigneeId = team.OwnerId, expectedCloseDateUtc = day, description = "Gold" }, "id version");
        await Sends(At("deals", deal), new { isWon = true, closedReason = "The terrace", closedReasonCategory = "Other", version = deal.GetProperty("version") }, "dealStageId dealStageName closedAtUtc");
        var task = await Sends("POST /api/tasks", new { title = "Call Otto", dueDateUtc = day, leadId = lead.GetProperty("id") });
        await Sends(At("tasks", task), new { title = "Call Nora", dueDateUtc = day, priority = "high", status = "in_progress", recurrence = "weekly", assigneeId = team.OwnerId, dealId = deal.GetProperty("id"), contactId = contact.GetProperty("id") });
        var bare = await Sends(At("tasks", task), new { clearDueDate = true, clearAssignee = true, clearDeal = true }, "id", back: false);
        new[] { "dueDateUtc", "assigneeId", "dealId" }.Should().OnlyContain(field => bare.GetProperty(field).ValueKind == JsonValueKind.Null, "each of these three takes something off");
        await Sends($"POST /api/tasks/{task.GetProperty("id")}/comments", new { body = "She called" }, "id authorName createdAtUtc");
        var call = await Sends("POST /api/activities", new { type = "call", subject = "Called", leadId = lead.GetProperty("id") });
        await Sends(At("activities", call), new { type = "call", subject = "Called twice", body = "Will come", occurredAtUtc = "2026-01-05T09:00:00Z", outcome = "connected", durationMinutes = 5, direction = "outbound" });
        (await team.Rep.PostAsync("/api/tags", Body(new { name = "VIP" }))).EnsureSuccessStatusCode();
        using var tagged = await ClaudeDoor.JsonAsync(await team.Rep.PostAsync("/api/assistant/tags", Body(new { record = new { kind = "lead", id = lead.GetProperty("id") }, add = new[] { "VIP" } })));
        missing.AddRange("record.kind record.id record.name tags added removed".Split(' ').Where(field => !Has(tagged.RootElement, field)).Select(field => $"tags: {field}"));

        missing.Should().BeEmpty();
    }

    /// <summary>Whether the answer has this field, such as "items.name". In a list, one entry with it is enough.</summary>
    private static bool Has(JsonElement element, string field)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().Any(entry => Has(entry, field));
        var parts = field.Split('.', 2);
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(parts[0], out var value) && (parts.Length == 1 || Has(value, parts[1]));
    }
}
