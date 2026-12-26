using System.Text.Json;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests.Helpers;

/// <summary>
/// A club with one record of every kind Claude can find, for the tests of what it looks up. Ben has
/// a private deal ("Regatta") with everything that can hang on one; Anna, who sells as he does, may
/// not know of it. What is closed to Claude says <see cref="Secret"/>, or is <see cref="SecretAmount"/>.
/// </summary>
public sealed class FindWorld : IAsyncDisposable
{
    public const string Secret = "stays-in-the-app";
    public const decimal SecretAmount = 4242.42m;

    /// <summary>In the name or text of everything that belongs to Ben's private deal, and of nothing else.</summary>
    public const string Private = "Regatta";

    public static readonly DateTime Now = DateTime.UtcNow;

    public WebApplicationFactory<Program> App { get; }
    public Guid Club { get; private set; }

    private FindWorld(WebApplicationFactory<Program> app) => App = app.WithTheDoorOpen();

    /// <summary>The owner, two salespeople and someone who may only look.</summary>
    public (HttpClient Client, Guid Id) Olivia, Anna, Ben, Vera;

    /// <summary>One record of every kind; for the lead, contact, company and deal the one with the most on it.</summary>
    public Dictionary<string, Guid> Ids { get; } = LookKinds.All.ToDictionary(k => k, _ => Guid.NewGuid());

    /// <summary>Ben's private deal and what hangs on it.</summary>
    public Dictionary<string, Guid> Hidden { get; } = new[] { "deal", "task", "note", "contract" }.ToDictionary(k => k, _ => Guid.NewGuid());

    /// <param name="app">A running app, when it is not to be one that keeps its data in memory.</param>
    public static async Task<FindWorld> OpenAsync(Action<FindWorld, AppDbContext>? more = null, WebApplicationFactory<Program>? app = null)
    {
        var world = new FindWorld(app ?? new CustomWebApplicationFactory());
        var owner = await world.App.SignInOwnerAsync();
        world.Club = await CreateAsync(world.App, owner.UserId, "Lake Club");
        world.Olivia = (owner.Client.In(world.Club), owner.UserId);
        world.Anna = await world.JoinAsync("anna@example.com", OrgMemberRole.Member);
        world.Ben = await world.JoinAsync("ben@example.com", OrgMemberRole.Member);
        world.Vera = await world.JoinAsync("vera@example.com", OrgMemberRole.Viewer);
        world.Ids[LookKinds.Colleague] = world.Anna.Id;
        await world.App.ChangeAsync(world.Fill);
        if (more != null) await world.App.ChangeAsync(db => more(world, db));
        return world;
    }

    public ValueTask DisposeAsync() => App.DisposeAsync();

    /// <summary>A test on a real SQL Server, which is told the name of its database.</summary>
    public static async Task OnSqlServerAsync(Func<FindWorld, string, Task> test)
    {
        await SqlServerApp.WaitForServerAsync();
        var database = await SqlServerApp.NewDatabaseAsync();
        try
        {
            await using var world = await OpenAsync(app: SqlServerApp.Start(database));
            await test(world, database);
        }
        finally
        {
            await SqlServerApp.DropDatabaseAsync(database);
        }
    }

    public static Task OnSqlServerAsync(Func<FindWorld, Task> test) => OnSqlServerAsync((world, _) => test(world));

    private async Task<(HttpClient, Guid)> JoinAsync(string email, OrgMemberRole role)
    {
        var (client, id) = await SignInAsync(App, email);
        await AddMemberAsync(App, Club, id, role);
        return (client.In(Club), id);
    }

    /// <summary>The answer, which holds nothing that is closed to Claude.</summary>
    public static async Task<JsonElement> ReadAsync(HttpResponseMessage res)
    {
        using var json = await ClaudeDoor.JsonAsync(res);
        var text = json.RootElement.GetRawText();
        // Not "4242" alone, which an id may hold.
        text.Should().NotContain(Secret).And.NotContain("4242.4").And.NotContain("4,242");
        return json.RootElement.Clone();
    }

    public static async Task<JsonElement> RecordAsync(HttpClient client, string kind, Guid id) =>
        await ReadAsync(await client.GetAsync($"/api/assistant/look/record/{kind}/{id}"));

    public Task<JsonElement> RecordAsync(HttpClient client, string kind) => RecordAsync(client, kind, Ids[kind]);

    /// <summary>Claude's answer to one of the questions that are sent as JSON: "search", "activity" or "changes".</summary>
    public static async Task<JsonElement> AskAsync(HttpClient client, string address, object question) =>
        await ReadAsync(await client.PostAsync($"/api/assistant/look/{address}", Body(question)));

    /// <summary>What a list or a search named, in its order.</summary>
    public static List<(string? Kind, Guid Id)> Named(JsonElement answer, string list = "items") =>
        answer.GetProperty(list).EnumerateArray().Select(r => (r.GetProperty("kind").GetString(), r.GetProperty("id").GetGuid())).ToList();

    /// <summary>One of the two modules switched off, as in the workspace's settings.</summary>
    public Task SwitchOffAsync(string? module) => App.ChangeAsync(db =>
    {
        var club = db.Organizations.Single(o => o.Id == Club);
        (club.SalesModuleOff, club.ClubModuleOff) = (module == "sales", module == "club");
    });

    private void Fill(AppDbContext db)
    {
        foreach (var (id, name) in new[] { (Olivia.Id, "Olivia Roth"), (Anna.Id, "Anna Meier"), (Ben.Id, "Ben Favre"), (Vera.Id, "Vera Lang") })
            db.Users.Single(u => u.Id == id).Name = name;
        var team = new SalesTeam { Id = Guid.NewGuid(), OrganizationId = Club, Name = "Riviera", CreatedAtUtc = Now };
        db.SalesTeams.Add(team);
        db.SalesTeamMembers.Add(new SalesTeamMember { TeamId = team.Id, UserId = Anna.Id });

        var pipeline = new Pipeline { Id = Guid.NewGuid(), OrganizationId = Club, Name = "Memberships" };
        DealStage Stage(string name, int order, bool won = false, bool lost = false) => new() { Id = Guid.NewGuid(), PipelineId = pipeline.Id, Name = name, DisplayOrder = order, IsWon = won, IsLost = lost };
        var stages = new[] { Stage("Offer", 1), Stage("Talks", 2), Stage("Won", 3, won: true), Stage("Lost", 4, lost: true) };
        db.Pipelines.Add(pipeline);
        db.DealStages.AddRange(stages);

        var (lead, contact, company, deal) = (Ids["lead"], Ids["contact"], Ids["company"], Ids["deal"]);
        db.Companies.Add(new Company { Id = company, UserId = Anna.Id, OrganizationId = Club, Name = "Garage Perret SA", Industry = "Cars", Location = "Vevey", CreatedAtUtc = Now.AddDays(-90) });
        db.Contacts.Add(new Contact
        {
            Id = contact, UserId = Anna.Id, OrganizationId = Club, Name = "Käthi Keller", Email = "kaethi@example.com", Phone = "+41 79 302 78 63", CompanyId = company, JobTitle = "Owner",
            ConvertedFromLeadId = lead, CreatedAtUtc = Now.AddDays(-60),
        });
        db.Leads.Add(new Lead
        {
            Id = lead, UserId = Anna.Id, OrganizationId = Club, AssignedToUserId = Anna.Id, Name = "Käthi Keller", Email = "kaethi@example.com", Phone = "+41 79 302 78 63", CompanyId = company,
            Status = "Connected", Source = "Website", City = "Vevey", Description = "Is there a berth for our boat?", CreatedAtUtc = Now.AddDays(-80), ConvertedToContactId = contact, Version = Guid.NewGuid(),
            PipelineState = """{"outreachStatus":"contacted","outreachDate":"2026-11-02","contactOutcome":"meeting_scheduled","meetingDate":"2026-11-09","meetingAttended":true}""",
        });
        foreach (var (from, to, daysAgo, by) in new[] { (null, "New", 80, Anna.Id), ("New", "Connected", 70, Ben.Id) })
            db.LeadStatusEvents.Add(new LeadStatusEvent { Id = Guid.NewGuid(), LeadId = lead, OrganizationId = Club, FromStatus = from, ToStatus = to, ChangedByUserId = by, ChangedAtUtc = Now.AddDays(-daysAgo) });

        Deal DealOf(Guid id, string name, Guid owner, decimal amount) => new()
        {
            Id = id, UserId = owner, OrganizationId = Club, AssigneeId = owner, Name = name, Value = $"{amount}", Amount = amount, Currency = "CHF", CompanyId = company, ContactId = contact,
            PipelineId = pipeline.Id, DealStageId = stages[1].Id, Stage = "Talks", ExpectedCloseDateUtc = WorkspaceToday.AddDays(20), CreatedAtUtc = Now.AddDays(-30), Version = Guid.NewGuid(),
        };
        var secret = DealOf(Hidden["deal"], $"{Private} of the year", Ben.Id, 77000);
        (secret.IsPrivate, secret.CreatedAtUtc) = (true, Now.AddDays(-31));
        db.Deals.AddRange(DealOf(deal, "Company membership", Anna.Id, 12500), secret);
        foreach (var id in new[] { deal, secret.Id })
        {
            db.DealStageChanges.Add(new DealStageChange { Id = Guid.NewGuid(), DealId = id, ToDealStageId = stages[0].Id, ToStageName = "Offer", ChangedByUserId = Anna.Id, ChangedAtUtc = Now.AddDays(-30) });
            db.DealStageChanges.Add(new DealStageChange { Id = Guid.NewGuid(), DealId = id, FromDealStageId = stages[0].Id, FromStageName = "Offer", ToDealStageId = stages[1].Id, ToStageName = "Talks", ChangedByUserId = Ben.Id, ChangedAtUtc = Now.AddDays(-10) });
        }
        db.DealLineItems.Add(new DealLineItem { Id = Guid.NewGuid(), DealId = deal, Name = "Seats", Quantity = 5, UnitPrice = 2500 });

        db.TaskItems.AddRange(
            new TaskItem { Id = Ids["task"], UserId = Anna.Id, OrganizationId = Club, AssigneeId = Anna.Id, Title = "Send the offer", Description = Secret, Notes = Secret, DueDateUtc = Now.AddDays(-2), LeadId = lead, CreatedAtUtc = Now.AddDays(-5) },
            new TaskItem { Id = Hidden["task"], UserId = Ben.Id, OrganizationId = Club, AssigneeId = Ben.Id, Title = $"Call about the {Private}", DueDateUtc = Now.AddDays(2), DealId = secret.Id, ContactId = contact, CreatedAtUtc = Now.AddDays(-5) });
        db.TaskComments.Add(new TaskComment { Id = Guid.NewGuid(), TaskItemId = Ids["task"], AuthorId = Ben.Id, Body = "She prefers French.", CreatedAtUtc = Now.AddDays(-1) });

        Activity Entry(Guid id, string type, string body, int daysAgo, Guid? leadId = null, Guid? dealId = null, Guid? contactId = null) => new()
        {
            Id = id, UserId = Ben.Id, OrganizationId = Club, Type = type, Subject = type, Body = body, LeadId = leadId, DealId = dealId, ContactId = contactId, OccurredAtUtc = Now.AddDays(-daysAgo), CreatedAtUtc = Now,
        };
        var reply = Entry(Ids["email"], "email", "Please call me in the morning.", 3, leadId: lead);
        (reply.Direction, reply.Participants) = ("inbound", "kaethi@example.com");
        db.Activities.AddRange(
            Entry(Ids["note"], "note", "Asked about the boat dock.", 9, contactId: contact),
            Entry(Ids["call"], "call", "Wants to visit in January.", 6, dealId: deal),
            reply,
            Entry(Hidden["note"], "note", $"The {Private} needs a sponsor.", 1, dealId: secret.Id, contactId: contact));

        // One asked for on the website, which is on the lead's timeline under the same id.
        db.MeetingBookings.Add(new MeetingBooking
        {
            Id = Ids["meeting"], OrganizationId = Club, LeadId = lead, BookingId = "b1", StartsAtUtc = Now.AddDays(4), DurationMinutes = 45, Status = MeetingBookingStatuses.Requested, Place = "Café at the station", CreatedAtUtc = Now.AddDays(-1),
        });
        db.Activities.Add(Entry(Ids["meeting"], "meeting", "Coffee, and a walk through the harbour.", -4, leadId: lead));

        Contract ContractOf(Guid id, string title, Guid? leadId, Guid? dealId) => new()
        {
            Id = id, OrganizationId = Club, LeadId = leadId, DealId = dealId, Title = title, Status = ContractStatuses.Sent, Body = Secret, DepositAmount = SecretAmount, DepositCurrency = "CHF",
            CounterpartyName = "Käthi Keller", CounterpartyEmail = "kaethi@example.com", ClientSignatureName = Secret, CreatedByUserId = Anna.Id, CreatedAtUtc = Now.AddDays(-9), UpdatedAtUtc = Now, SentAtUtc = Now.AddDays(-8),
        };
        db.Contracts.AddRange(ContractOf(Ids["contract"], "Membership agreement", lead, null), ContractOf(Hidden["contract"], $"{Private} agreement", null, secret.Id));

        var sequence = new OutreachSequence { Id = Guid.NewGuid(), UserId = Anna.Id, OrganizationId = Club, Name = "Welcome", Status = "active", CreatedAtUtc = Now };
        db.OutreachSequences.Add(sequence);
        db.OutreachSteps.AddRange(Enumerable.Range(0, 3).Select(i => new OutreachStep { Id = Guid.NewGuid(), SequenceId = sequence.Id, SortOrder = i }));
        db.OutreachEnrollments.Add(new OutreachEnrollment { Id = Guid.NewGuid(), SequenceId = sequence.Id, OrganizationId = Club, EnrolledByUserId = Anna.Id, TargetId = lead, TargetName = "Käthi Keller", CurrentStep = 1, EnrolledAtUtc = Now, NextActionAtUtc = Now.AddDays(3) });

        var tag = new Tag { Id = Guid.NewGuid(), OrganizationId = Club, OwnerUserId = Anna.Id, Name = "Sailor", CreatedAtUtc = Now };
        db.Tags.Add(tag);
        db.RecordTags.Add(new RecordTag { Id = Guid.NewGuid(), OrganizationId = Club, OwnerUserId = Anna.Id, TagId = tag.Id, EntityType = "lead", RecordId = lead });
        CustomFieldDefinition Field(string type, string key, string label) => new() { Id = Guid.NewGuid(), OrganizationId = Club, OwnerUserId = Anna.Id, EntityType = type, Key = key, Label = label, Type = "multiselect", OptionsJson = """["Golf","Sailing","Wine"]""" };
        var (boats, interests) = (Field("lead", "hobbies", "Hobbies"), Field("member", "interests", "Interests"));
        db.CustomFieldDefinitions.AddRange(boats, interests);
        foreach (var (field, record) in new[] { (boats, lead), (interests, Ids["member"]) })
            db.CustomFieldEntries.AddRange(new[] { "Wine", "Sailing" }.Select(o => new CustomFieldEntry { Id = Guid.NewGuid(), OrganizationId = Club, OwnerUserId = Anna.Id, EntityType = field.EntityType, RecordId = record, FieldId = field.Id, TextValue = o, TextKey = o }));

        FillClub(db);
    }

    private void FillClub(AppDbContext db)
    {
        var (member, club, space) = (Ids["member"], Club, Ids["space"]);
        db.ClubMembers.Add(new ClubMember
        {
            Id = member, OrganizationId = club, OwnerUserId = Anna.Id, FirstName = "Bruno", LastName = "Aebi", Email = $"{Secret}@example.com", Phone = $"+41 79 {Secret}", Tier = "Gold", Status = "Active",
            JoinedAtUtc = Now.AddYears(-3), RenewsAtUtc = Now.AddDays(100), DuesAmount = SecretAmount, HouseAccountBalance = -SecretAmount, Notes = Secret, ContactId = Ids["contact"],
        });
        db.ClubVisits.Add(new ClubVisit { Id = Guid.NewGuid(), OrganizationId = club, MemberId = member, MemberName = "Bruno Aebi", Venue = "Bar", VisitedAtUtc = Now.AddDays(-4), GuestCount = 2, Notes = Secret });
        db.ClubApplications.Add(new ClubApplication
        {
            Id = Ids["applicant"], OrganizationId = club, FirstName = "Theo", LastName = "Baumann", Email = "theo@example.com", RequestedTier = "Silver", Status = ApplicationStatuses.Waitlisted, SubmittedAtUtc = Now.AddDays(-20),
            ReasonForJoining = "We sail every weekend.", ReviewerNotes = Secret, ProposerMemberId = member, CreatedAtUtc = Now,
        });
        db.ClubEvents.Add(new ClubEvent
        {
            Id = Ids["event"], OrganizationId = club, Name = "Summer concert", Location = "Terrace", Status = ClubEventStatuses.Published, Capacity = 40, UnnamedSeats = 3, MemberPrice = SecretAmount, GuestPrice = SecretAmount,
            StartAtUtc = Now.AddDays(12), EndAtUtc = Now.AddDays(12).AddHours(3), CreatedAtUtc = Now, UpdatedAtUtc = Now,
        });
        db.ClubEventRegistrations.AddRange(
            new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = club, EventId = Ids["event"], MemberId = member, Name = "Bruno Aebi", Status = RegistrationStatuses.Reserved, TicketPrice = SecretAmount, RegisteredAtUtc = Now },
            new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = club, EventId = Ids["event"], Name = "Guest of Bruno", Email = $"{Secret}@example.com", Status = RegistrationStatuses.Waitlisted, RegisteredAtUtc = Now },
            new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = club, EventId = Ids["event"], Name = "Left again", Status = RegistrationStatuses.Cancelled, CancelReason = Secret, RegisteredAtUtc = Now });
        db.ClubResources.Add(new ClubResource { Id = space, OrganizationId = club, Name = "Salon Bleu", Kind = "Dining", Capacity = 24, DepositAmount = 50, NoShowFee = SecretAmount, CreatedAtUtc = Now, UpdatedAtUtc = Now });
        db.ClubPrivateEvents.Add(new ClubPrivateEvent
        {
            Id = Ids["private_event"], OrganizationId = club, Title = "Perret wedding", CompanyId = Ids["company"], DealId = Hidden["deal"], Status = PrivateEventStatuses.Confirmed, GuestCount = 60, Notes = Secret, DepositAmount = SecretAmount,
            StartAtUtc = Now.AddDays(30), EndAtUtc = Now.AddDays(30).AddHours(8), CreatedAtUtc = Now, UpdatedAtUtc = Now,
        });
        ClubReservation Booking(Guid id, int days, Guid? memberId, Guid? privateEventId, string name) => new()
        {
            Id = id, OrganizationId = club, ResourceId = space, ResourceName = "Salon Bleu", MemberId = memberId, PrivateEventId = privateEventId, MemberName = name, MemberEmail = $"{Secret}@example.com", PartySize = 6,
            StartAtUtc = Now.AddDays(days), EndAtUtc = Now.AddDays(days).AddHours(2), Status = ReservationStatuses.Confirmed, Notes = Secret, DepositAmount = SecretAmount, CreatedAtUtc = Now, UpdatedAtUtc = Now,
        };
        db.ClubReservations.AddRange(Booking(Ids["booking"], 5, member, null, "Bruno Aebi"), Booking(Guid.NewGuid(), 30, null, Ids["private_event"], "Perret wedding"));
    }
}
