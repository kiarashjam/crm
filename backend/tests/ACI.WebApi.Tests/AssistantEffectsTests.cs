using System.Net;
using System.Text.Json;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Services;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static ACI.WebApi.Tests.Helpers.ClubTeam;
using static ACI.WebApi.Tests.Helpers.Workspaces;
using TestClock = ACI.WebApi.Tests.AutomationRunsTests.TestClock;

namespace ACI.WebApi.Tests;

/// <summary>
/// The question that Claude puts to a person says what a change will lead to. So these tests ask,
/// make the very change they asked about, let the rules finish, and look at what has come: that, and
/// nothing else, and nothing at all from asking.
/// </summary>
public class AssistantEffectsTests
{
    private readonly TestClock _clock = new();

    /// <summary>The club's website, which takes every answer to a meeting.</summary>
    internal sealed class Website : IWebhookTransport
    {
        public Task<WebhookPostResult> PostAsync(Uri url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct = default)
        {
            var approved = JsonDocument.Parse(body).RootElement.GetProperty("payload").GetProperty("decision").GetString() == "approve";
            return Task.FromResult(new WebhookPostResult(200, null, JsonSerializer.Serialize(new { ok = true, status = approved ? "booked" : "declined", changed = true, emailed = true })));
        }
    }

    private void Services(IServiceCollection services) => services.AddSingleton<TimeProvider>(_clock).AddScoped<IWebhookTransport, Website>();

    private async Task InMemoryAsync(Func<ClubTeam, Task> scenario)
    {
        await using var team = await OpenAsync(new SsoApp().WithWebHostBuilder(host => host.ConfigureTestServices(Services)));
        await StatusesAsync(team);
        await scenario(team);
    }

    [Fact]
    public Task AStepOfALead() => InMemoryAsync(LeadStepAsync);

    [Fact]
    public Task ANewLead() => InMemoryAsync(NewLeadAsync);

    [Fact]
    public Task ADealThatMoves() => InMemoryAsync(DealAsync);

    [Fact]
    public Task APrivateDealThatIsGivenAway() => InMemoryAsync(PrivateDealAsync);

    [Fact]
    public Task ABooking() => InMemoryAsync(BookingAsync);

    [Fact]
    public Task ASignUpForAnEvent() => InMemoryAsync(SignUpAsync);

    [Fact]
    public Task ACheckIn() => InMemoryAsync(CheckInAsync);

    [Fact]
    public Task AnAnswerToAMeeting() => InMemoryAsync(MeetingAsync);

    [Fact]
    public Task AnotherDayForATask() => InMemoryAsync(TaskDayAsync);

    /// <summary>All of it on a real server, which has to translate every question.</summary>
    [SqlServerFact]
    public Task OnSqlServer() => OnSqlServerAsync(async team =>
    {
        await StatusesAsync(team);
        foreach (var scenario in new Func<ClubTeam, Task>[] { LeadStepAsync, NewLeadAsync, DealAsync, PrivateDealAsync, BookingAsync, SignUpAsync, CheckInAsync, MeetingAsync, TaskDayAsync })
            await scenario(team);
    }, Services);

    // ── what each change leads to ────────────────────────────────────────────

    private async Task LeadStepAsync(ClubTeam team)
    {
        await RulesAsync(team,
            Rule("After the first call", "lead.status_changed", null, Email("Good to talk, {{firstName}}"), ToDo("Prepare the tour"), Tell(team.OwnerId)),
            Rule("Only from the fair", "lead.status_changed", If("source", "is", "Fair"), ToDo("Send the photos")),
            Rule("Back from lost", "lead.status_changed", If("fromStatus", "is", "Lost / Not Interested"), ToDo("They came back")),
            Rule("Welcome", "lead.created", null, Email("Welcome")));
        var ueli = await LeadAsync(team, "Ueli Örtli", "ueli@example.com");

        var called = await ComesTrueAsync(team, team.Rep, "lead_step", ueli, new { pipelineState = """{"outreachStatus":"contacted"}""" });
        Statuses(called).Should().Be(("New", "Contacted"));
        (await LeadStatusAsync(team, ueli)).Should().Be("Contacted");
        string[] first = ["After the first call: email Good to talk, Ueli > Ueli Örtli; task Prepare the tour > René Rep; tell > Olga Owner"];
        Rules(called).Should().Equal(first);
        called.GetProperty("rules")[0].GetProperty("writesToPerson").GetBoolean().Should().BeTrue();

        // The same again moves nothing.
        var again = await ComesTrueAsync(team, team.Rep, "lead_step", ueli, new { pipelineState = """{"outreachStatus":"contacted"}""" });
        Statuses(again).Should().Be(("Contacted", "Contacted"));
        Rules(again).Should().BeEmpty();

        // Lost, and back: a rule runs once for the same lead and status, so the first one is not named again.
        Rules(await ComesTrueAsync(team, team.Rep, "lead_step", ueli, new { pipelineState = """{"stillInterested":false,"dropoutReason":"not_within_budget"}""" }))
            .Should().Equal(first);
        Rules(await ComesTrueAsync(team, team.Rep, "lead_step", ueli, new { status = "Contacted", pipelineState = """{"outreachStatus":null,"stillInterested":null,"dropoutReason":null}""" }))
            .Should().Equal("Back from lost: task They came back > René Rep");
    }

    private async Task NewLeadAsync(ClubTeam team)
    {
        var sequence = await OutreachAsync(team);
        await RulesAsync(team,
            Rule("Welcome", "lead.created", null, Email("Welcome to {{workspace}}"), Wait(2), Branch(If("status", "is", "New"), [ToDo("Ask how it went")], [Email("Glad to have you")])),
            Rule("Website leads", "lead.created", If("source", "is", "Website"), Assign(team.RepId), ToDo("Call within the hour"), new { type = "add_to_sequence", config = new { sequenceId = sequence } }));
        await team.App.ChangeAsync(db =>
        {
            // Every new lead goes to the next of the two: it is the owner's turn.
            db.LeadAssignmentRules.Add(new LeadAssignmentRule { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = "In turn", Kind = "RoundRobin", MemberUserIds = $"{team.RepId},{team.OwnerId}", LastIndex = 1 });
            db.Organizations.Single(o => o.Id == team.Org).OutboundWebhookUrl = "https://hooks.example.com/leads";
        });

        var website = new { name = "Anna Alder", email = "anna@alpine-tours.example.com", status = "New", source = "Website" };
        var fromWebsite = await ComesTrueAsync(team, team.Rep, "new_lead", null, website);
        Statuses(fromWebsite).Should().Be((null, "New"));
        Tells(fromWebsite).Should().Equal("Olga Owner");
        (await BellsAsync(team, team.OwnerId)).Should().Contain(b => b.Contains("Anna Alder"));
        Also(fromWebsite).Should().Equal("webhook");
        Rules(fromWebsite).Should().Equal(
            "Welcome: email Welcome to Lake Club > Anna Alder; task Ask how it went > whoever works it (if status is New); email Glad to have you > Anna Alder (unless status is New)",
            "Website leads: assign > René Rep; task Call within the hour > René Rep; sequence Outreach > Anna Alder");

        // The next one is the rep's own turn, and wants no email.
        await team.App.ChangeAsync(db => db.EmailSuppressions.Add(new EmailSuppression
        {
            Id = Guid.NewGuid(), OrganizationId = team.Org, Email = "beat@example.com", Reason = EmailSuppressionReasons.Unsubscribed, CreatedAtUtc = DateTime.UtcNow,
        }));
        var unsubscribed = await ComesTrueAsync(team, team.Rep, "new_lead", null, new { name = "Beat Brunner", email = "beat@example.com", status = "New", source = "Phone" });
        Tells(unsubscribed).Should().BeEmpty("the rep makes it and it is the rep's turn");
        unsubscribed.GetProperty("rules").EnumerateArray().Single().GetProperty("writesToPerson").GetBoolean().Should().BeFalse();

        await RefusedAlikeAsync(team.Rep, "new_lead", null, website, HttpStatusCode.Conflict);
        await RefusedAlikeAsync(team.Rep, "new_lead", null, new { name = "Carla Conti", email = "not an address", status = "New" });

        // It is the owner's turn again, and what a rule gives away in a week is still with her today.
        await RulesAsync(team,
            Rule("In a week", "lead.created", null, Wait(7), Assign(team.RepId), ToDo("Take it over")),
            Rule("Today", "lead.created", null, ToDo("Say hello")));
        await team.App.ChangeAsync(db => db.Organizations.Single(o => o.Id == team.Org).OutboundWebhookUrl = null);
        var last = await ComesTrueAsync(team, team.Rep, "new_lead", null, new { name = "Dora Dahl", email = "dora@example.com", status = "New" });
        Rules(last).Should().Equal("In a week: assign > René Rep; task Take it over > René Rep", "Today: task Say hello > Olga Owner");
        Also(last).Should().BeEmpty("the club has no webhook any more");
    }

    private async Task DealAsync(ClubTeam team)
    {
        await RulesAsync(team,
            Rule("Hand over", "deal.stage_changed", null, Assign(team.OwnerId), ToDo("Check the file")),
            Rule("From the tour", "deal.stage_changed", If("fromStage", "is", "Tour"), ToDo("Never: it came from the enquiries")),
            Rule("Big win", "deal.won", If("value", "gt", "1000"), ToDo("Send the contract"), Email("Nobody to write to")),
            Rule("Lost", "deal.lost", null, Tell(team.OwnerId)));
        var (pipeline, enquiry, signed, declined) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var (wedding, party, secret) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await team.App.ChangeAsync(db =>
        {
            db.Pipelines.Add(new Pipeline { Id = pipeline, OrganizationId = team.Org, Name = "Memberships" });
            db.DealStages.AddRange(
                new DealStage { Id = enquiry, PipelineId = pipeline, Name = "Enquiry", DisplayOrder = 1 },
                new DealStage { Id = signed, PipelineId = pipeline, Name = "Signed", DisplayOrder = 2, IsWon = true },
                new DealStage { Id = declined, PipelineId = pipeline, Name = "Declined", DisplayOrder = 3, IsLost = true });
            foreach (var (id, name, isPrivate) in new[] { (wedding, "Alpine wedding", false), (party, "Summer party", false), (secret, "The founder's secret", true) })
                db.Deals.Add(new Deal
                {
                    Id = id, OrganizationId = team.Org, UserId = team.OwnerId, AssigneeId = isPrivate ? team.OwnerId : team.RepId, IsPrivate = isPrivate, Name = name,
                    Value = "", Amount = 2000, Currency = "CHF", PipelineId = pipeline, DealStageId = enquiry, Stage = "Enquiry", CreatedAtUtc = DateTime.UtcNow,
                });
        });

        // The first rule gives it to the owner, so the second one's task is the owner's too.
        var won = await ComesTrueAsync(team, team.Rep, "deal", wedding, new { dealStageId = signed });
        Statuses(won).Should().Be(("Enquiry", "Signed (won)"));
        Rules(won).Should().Equal("Hand over: assign > Olga Owner; task Check the file > Olga Owner", "Big win: task Send the contract > Olga Owner");

        var lost = await ComesTrueAsync(team, team.Rep, "deal", party, new { isWon = false, closedReason = "Too expensive", assigneeId = team.OwnerId });
        Statuses(lost).Should().Be(("Enquiry", "Declined (lost)"));
        Rules(lost).Should().Equal("Hand over: assign > Olga Owner; task Check the file > Olga Owner", "Lost: tell > Olga Owner");
        Tells(lost).Should().Equal("Olga Owner");
        (await BellsAsync(team, team.OwnerId)).Should().Contain(b => b.Contains("Summer party"));

        // A new deal starts no rule; whoever it is made for hears of it.
        var made = await ComesTrueAsync(team, team.Owner, "deal", null, new { name = "Birthday", amount = 300, dealStageId = enquiry, assigneeId = team.RepId });
        Statuses(made).Should().Be((null, "Enquiry"));
        Rules(made).Should().BeEmpty();
        Tells(made).Should().Equal("René Rep");

        await RefusedAlikeAsync(team.Rep, "deal", secret, new { dealStageId = signed }, HttpStatusCode.NotFound);
        await RefusedAlikeAsync(team.Rep, "deal", party, new { name = "Party", version = Guid.NewGuid() }, HttpStatusCode.Conflict);
    }

    private async Task PrivateDealAsync(ClubTeam team)
    {
        await RulesAsync(team, Rule("Hand over", "deal.won", null, Assign(team.OwnerId)));

        // The rep sees the owner's private deal because it is given to him, and no longer than that.
        await OutOfSightAsync(true, team.Rep, team.OwnerId, new { assigneeId = team.OwnerId });
        await OutOfSightAsync(true, team.Rep, team.OwnerId, new { assigneeId = (Guid?)null });
        await OutOfSightAsync(true, team.Rep, team.OwnerId, new { isWon = true, closedReason = "The terrace" }); // the rule gives it away
        await OutOfSightAsync(false, team.Rep, team.OwnerId, new { name = "Board seats" });
        await OutOfSightAsync(false, team.Rep, team.RepId, new { assigneeId = team.OwnerId });
        await OutOfSightAsync(false, team.Rep, team.OwnerId, new { assigneeId = team.OwnerId }, isPrivate: false);
        await OutOfSightAsync(false, team.Owner, team.RepId, new { assigneeId = (Guid?)null });

        async Task OutOfSightAsync(bool gone, HttpClient who, Guid madeBy, object change, bool isPrivate = true)
        {
            var id = Guid.NewGuid();
            await team.App.ChangeAsync(db => db.Deals.Add(new Deal
            {
                Id = id, OrganizationId = team.Org, UserId = madeBy, AssigneeId = team.RepId, IsPrivate = isPrivate, Name = "Board seat", Value = "", Currency = "CHF", Stage = "Talks", CreatedAtUtc = DateTime.UtcNow,
            }));

            var said = await ComesTrueAsync(team, who, "deal", id, change);

            Also(said).Should().Equal(gone ? ["out_of_sight"] : [], $"{change}");
            (await who.GetAsync($"/api/deals/{id}")).StatusCode.Should().Be(gone ? HttpStatusCode.NotFound : HttpStatusCode.OK, $"{change}");
        }
    }

    private async Task BookingAsync(ClubTeam team)
    {
        await RulesAsync(team,
            Rule("Confirm", "reservation.created", null, Email("Your table, {{firstName}}", "service")),
            Rule("Wine offers", "reservation.created", null, Email("Wines of the month", "marketing")),
            Rule("Members", "reservation.created", If("forMember", "is_true"), Until("start", -1), ToDo("Lay the table")));
        var member = await IdAsync(team.Owner.PostAsync("/api/members", Body(new { firstName = "Clara", lastName = "Keller", email = "clara@example.com", tier = "Gold", status = "Active" })));
        // Hans pays for his household.
        var hans = await IdAsync(team.Owner.PostAsync("/api/members", Body(new { firstName = "Hans", lastName = "Keller", email = "hans@example.com", tier = "Gold", status = "Active" })));
        var household = await IdAsync(team.Owner.PostAsync("/api/households", Body(new { name = "Keller", primaryMemberId = hans })));
        (await team.Owner.PostAsync($"/api/households/{household}/members", Body(new { memberId = member, role = "Spouse", rollUpBilling = true }))).EnsureSuccessStatusCode();
        var terrace = await IdAsync(team.Owner.PostAsync("/api/resources", Body(new { name = "Terrace", kind = "Dining", capacity = 8, depositAmount = 50 })));
        var library = await IdAsync(team.Owner.PostAsync("/api/resources", Body(new { name = "Library", kind = "Meeting", capacity = 4 })));
        var start = DateTime.UtcNow.Date.AddDays(9).AddHours(18);
        object Table(Guid resource, Guid? memberId, string? memberName = null) =>
            new { resourceId = resource, memberId, memberName, partySize = 2, startAtUtc = start, endAtUtc = start.AddHours(2) };

        // Clara has agreed to no marketing, so the wine offers are not named, and not sent.
        var dinner = await ComesTrueAsync(team, team.Owner, "booking", null, Table(terrace, member));
        Rules(dinner).Should().Equal("Confirm: email Your table, Clara > Clara Keller", "Members: task Lay the table > Olga Owner");
        Also(dinner).Should().Equal("charge Hans Keller 50 CHF");
        (await team.App.Services.Read(db => db.ClubCharges.Where(c => c.OrganizationId == team.Org).Select(c => new { c.MemberId, c.Amount }).Single())).Should().Be(new { MemberId = hans, Amount = 50m });

        Rules(await ComesTrueAsync(team, team.Owner, "booking", null, Table(library, null, "A guest"))).Should().BeEmpty("a guest gets no email, and is no member");

        await RefusedAlikeAsync(team.Owner, "booking", null, Table(library, member), HttpStatusCode.Conflict);
        await RefusedAlikeAsync(team.Rep, "booking", null, Table(library, member), HttpStatusCode.Forbidden);
    }

    private async Task SignUpAsync(ClubTeam team)
    {
        await RulesAsync(team,
            Rule("A seat", "event.registered", If("placeStatus", "is", "Reserved"), Email("See you there", "service"), Email("Doors open at 19:00", "service"), Email("À samedi", "service"), ToDo("Print the badge")),
            Rule("No seat", "event.registered", If("placeStatus", "is", "Waitlisted"), ToDo("Offer another date")));
        var (first, second) = (await MemberAsync("David"), await MemberAsync("Eva"));
        var start = DateTime.UtcNow.AddDays(7);
        var tasting = await IdAsync(team.Owner.PostAsync("/api/events", Body(new
        {
            name = "Tasting", startAtUtc = start, endAtUtc = start.AddHours(3), capacity = 1, status = "Published", memberPrice = 25,
        })));

        var seat = await ComesTrueAsync(team, team.Owner, "event_signup", tasting, new { memberId = first });
        Rules(seat).Should().Equal("A seat: email See you there > David Keller; email Doors open at 19:00 > David Keller; email À samedi > David Keller; task Print the badge > Olga Owner");
        Steps(seat.GetProperty("rules")[0]).Select(s => s.GetProperty("namesDay").ToString()).Should().Equal(["False", "", "", ""], "a number or a weekday can say when it is, and without one nobody reads it there");
        seat.GetProperty("sendsEmail").GetBoolean().Should().BeFalse("this server has no mail server");
        Also(seat).Should().Equal("charge David Keller 25 CHF");

        var waiting = await ComesTrueAsync(team, team.Owner, "event_signup", tasting, new { memberId = second });
        Rules(waiting).Should().Equal("No seat: task Offer another date > Olga Owner");
        waiting.GetProperty("statusAfter").GetString().Should().Be("Waitlisted");
        Also(waiting).Should().Equal("waiting_list Eva Keller");

        await RefusedAlikeAsync(team.Owner, "event_signup", tasting, new { memberId = first }, HttpStatusCode.Conflict);
        await RefusedAlikeAsync(team.Owner, "event_signup", Guid.NewGuid(), new { memberId = first }, HttpStatusCode.NotFound);

        Task<Guid> MemberAsync(string name) => IdAsync(team.Owner.PostAsync("/api/members", Body(new
        {
            firstName = name, lastName = "Keller", email = $"{name}@example.com", tier = "Gold", status = "Active",
        })));
    }

    private async Task CheckInAsync(ClubTeam team)
    {
        var clara = await IdAsync(team.Owner.PostAsync("/api/members", Body(new { firstName = "Clara", lastName = "Keller", email = "clara@example.com", tier = "Gold", status = "Active" })));
        Task<List<int>> EarnedAsync() => team.App.Services.Read(db => db.LoyaltyLedger.Where(e => e.MemberId == clara).Select(e => e.Points).ToList());
        var spa = new { memberId = clara, venue = "spa", guestCount = 1 };

        var made = await ComesTrueAsync(team, team.Owner, "check_in", null, spa);
        made.GetProperty("statusAfter").GetString().Should().Be("Spa", "as the settings write it");
        Also(made).Should().Equal("points Clara Keller 90");
        (await EarnedAsync()).Should().Equal(90);

        var visit = await team.App.Services.Read(db => db.ClubVisits.Where(v => v.MemberId == clara).Select(v => new { v.Id, v.VisitedAtUtc }).Single());
        var back = await ComesTrueAsync(team, team.Owner, "check_in_back", visit.Id, new { });
        back.GetProperty("statusBefore").GetString().Should().Be("Spa", "whoever is asked reads which check-in it is");
        back.GetProperty("also").EnumerateArray().First().GetProperty("at").GetDateTime().Should().Be(visit.VisitedAtUtc);
        Also(back).Select(a => a.Split(' ')[0]).Should().Equal("visit", "points");
        (await EarnedAsync()).Should().BeEmpty();

        // The desk may take nobody's check-in back, so it is told before it makes one.
        await team.App.ChangeAsync(db => db.OrganizationMembers.Single(m => m.OrganizationId == team.Org && m.UserId == team.RepId).PermissionPreset = MemberPermissions.FrontDeskPreset.Key);
        Also(await ComesTrueAsync(team, team.Rep, "check_in", null, spa)).Should().Equal("points Clara Keller 90", "for_good");
        var second = await team.App.Services.Read(db => db.ClubVisits.Single(v => v.MemberId == clara).Id);
        await RefusedAlikeAsync(team.Rep, "check_in_back", second, new { }, HttpStatusCode.Forbidden);
        await team.App.ChangeAsync(db => db.OrganizationMembers.Single(m => m.OrganizationId == team.Org && m.UserId == team.RepId).PermissionPreset = MemberPermissions.SalesRep.Key);

        await RefusedAlikeAsync(team.Rep, "check_in", null, spa, HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(team.Rep, "check_in_back", second, new { }, HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(team.Owner, "check_in", null, new { memberId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        await RefusedAlikeAsync(team.Owner, "check_in_back", visit.Id, new { }, HttpStatusCode.NotFound);
    }

    private async Task MeetingAsync(ClubTeam team)
    {
        await RulesAsync(team, Rule("A meeting", "lead.status_changed", null, ToDo("Book a room")));
        (await team.Owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = "https://club.example.com/hooks", defaultLanguage = "en" }))).EnsureSuccessStatusCode();
        (await team.Owner.PostAsync("/api/onboarding/settings/secret", null)).EnsureSuccessStatusCode();
        var (franz, gita) = (await LeadAsync(team, "Franz Frei", "franz@example.com"), await LeadAsync(team, "Gita Gerber", "gita@example.com"));
        var (tour, talk, past) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await team.App.ChangeAsync(db =>
        {
            foreach (var (id, lead, days) in new[] { (tour, franz, 5), (talk, gita, 6), (past, gita, -1) })
                db.MeetingBookings.Add(new MeetingBooking
                {
                    Id = id, OrganizationId = team.Org, LeadId = lead, BookingId = id.ToString("N"), StartsAtUtc = DateTime.UtcNow.AddDays(days), DurationMinutes = 45,
                    Status = MeetingBookingStatuses.Requested, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow,
                });
        });

        var approved = await ComesTrueAsync(team, team.Owner, "meeting_answer", tour, new { answer = "approve" });
        var (before, after) = Statuses(approved);
        before.Should().Be("New");
        after.Should().NotBe("New").And.Be(await LeadStatusAsync(team, franz));
        Rules(approved).Should().Equal("A meeting: task Book a room > René Rep");
        Tells(approved).Should().Equal("René Rep");
        (await BellsAsync(team, team.RepId)).Should().Contain(b => b.Contains("Franz Frei"));
        Also(approved).Should().Equal("website_confirms Franz Frei");

        var declined = await ComesTrueAsync(team, team.Rep, "meeting_answer", talk, new { answer = "decline" });
        Statuses(declined).Should().Be(("New", "New"));
        Rules(declined).Should().BeEmpty();
        Also(declined).Should().Equal("website_declines Gita Gerber");
        Tells(declined).Should().BeEmpty("the rep, who works the lead, answers it");

        await RefusedAlikeAsync(team.Owner, "meeting_answer", talk, new { answer = "approve" });
        await RefusedAlikeAsync(team.Owner, "meeting_answer", past, new { answer = "approve" });
    }

    private async Task TaskDayAsync(ClubTeam team)
    {
        await RulesAsync(team, Rule("Too late", "task.overdue", If("priority", "is", "high"), Tell(team.OwnerId)));
        var (offer, letter, chairs, done, secret, deal) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await team.App.ChangeAsync(db =>
        {
            db.Deals.Add(new Deal { Id = deal, OrganizationId = team.Org, UserId = team.OwnerId, Name = "Another secret", Value = "", IsPrivate = true, CreatedAtUtc = DateTime.UtcNow });
            Add(offer, "Send the offer");
            Add(letter, "Write the letter");
            Add(chairs, "Order the chairs", t => t.Priority = ACI.Domain.Enums.TaskPriority.Low);
            Add(done, "Done already", t => { t.Status = ACI.Domain.Enums.TaskStatus.Completed; t.Completed = true; });
            Add(secret, "About the secret", t => { t.DealId = deal; t.AssigneeId = team.OwnerId; });

            void Add(Guid id, string title, Action<TaskItem>? more = null)
            {
                var task = new TaskItem
                {
                    Id = id, OrganizationId = team.Org, UserId = team.OwnerId, AssigneeId = team.RepId, Title = title, Priority = ACI.Domain.Enums.TaskPriority.High,
                    ReminderDateUtc = new DateTime(2099, 5, 4, 10, 0, 0, DateTimeKind.Utc), CreatedAtUtc = DateTime.UtcNow,
                };
                more?.Invoke(task);
                db.TaskItems.Add(task);
            }
        });

        var late = await ComesTrueAsync(team, team.Rep, "task_day", offer, new { dueDateUtc = DateTime.UtcNow.AddHours(-1) });
        Rules(late).Should().Equal("Too late: tell > Olga Owner");
        Also(late).Should().Equal("reminder_stays 2099-05-04T10:00:00Z");

        // For a day to come, the rule starts on that day: here it has come before the reminders are next gone through.
        var soon = await EffectsAsync(team.Rep, "task_day", letter, new { dueDateUtc = new DateTime(2099, 5, 6, 8, 0, 0, DateTimeKind.Utc) });
        Rules(soon).Should().Equal("Too late: tell > Olga Owner");
        Steps(soon.GetProperty("rules")[0]).Single().GetProperty("at").GetString().Should().Be("2099-05-06T08:00:00Z");

        // Judged by what the task would be, not by what it is.
        Rules(await EffectsAsync(team.Rep, "task_day", chairs, new { dueDateUtc = DateTime.UtcNow.AddHours(-1) })).Should().BeEmpty("nobody minds about it");
        var urgent = await ComesTrueAsync(team, team.Rep, "task_day", chairs, new { dueDateUtc = DateTime.UtcNow.AddHours(-1), priority = "high", assigneeId = team.OwnerId, clearReminderDate = true });
        Rules(urgent).Should().Equal("Too late: tell > Olga Owner");
        Tells(urgent).Should().Equal("Olga Owner");
        Also(urgent).Should().BeEmpty();
        (await BellsAsync(team, team.OwnerId)).Should().Contain(b => b.Contains("Order the chairs"));

        var made = await ComesTrueAsync(team, team.Owner, "task_day", null, new { title = "Order the cake", priority = "high", dueDateUtc = DateTime.UtcNow.AddHours(-1), assigneeId = team.RepId });
        Rules(made).Should().Equal("Too late: tell > Olga Owner");
        Tells(made).Should().Equal("René Rep");
        (await BellsAsync(team, team.RepId)).Should().Contain(b => b.Contains("Order the cake"));

        Rules(await ComesTrueAsync(team, team.Rep, "task_day", done, new { dueDateUtc = DateTime.UtcNow.AddHours(-1) })).Should().BeEmpty("it is done");
        await RefusedAlikeAsync(team.Rep, "task_day", secret, new { dueDateUtc = DateTime.UtcNow.AddDays(1) }, HttpStatusCode.NotFound);
        await RefusedAlikeAsync(team.Owner, "task_day", secret, new { dueDateUtc = DateTime.UtcNow.AddDays(1), assigneeId = team.RepId });
        await RefusedAlikeAsync(team.Owner, "task_day", null, new { title = "Read the secret", dealId = deal, assigneeId = team.RepId });
    }

    // ── sending hours, and what cannot be asked ──────────────────────────────

    [Fact]
    public Task AnEmailWithSendingHoursIsSaidForTheHourItLeaves() => InMemoryAsync(async team =>
    {
        await RulesAsync(team, new
        {
            name = "In office hours", trigger = "lead.created", sendWindow = new { days = new[] { 1, 2, 3, 4, 5 }, start = "08:00", end = "18:00" },
            actions = new[] { Email("Good morning"), ToDo("Call them") },
        });
        _clock.Set(new DateTime(2027, 3, 5, 20, 30, 0)); // a Friday evening

        var said = await ComesTrueAsync(team, team.Rep, "new_lead", null, new { name = "Hans Huber", email = "hans@example.com", status = "New" });

        Steps(said.GetProperty("rules")[0]).Select(s => s.GetProperty("at").GetString()).Should().Equal(new[] { "2027-03-08T07:00:00Z", "2027-03-08T07:00:00Z" }, "it is eight o'clock then");
    });

    [Fact]
    public Task WhatCannotBeAnsweredIsRefused() => InMemoryAsync(async team =>
    {
        var lead = await LeadAsync(team, "Ueli Örtli", "ueli@example.com");
        async Task<string> Refused(object question, string errorType = "invalid") => await RefusedAsync(team.Rep, "effects", question, errorType);

        (await Refused(new { change = "newsletter", values = new { } }, "unknown_choice")).Should().Be(
            "There is no change \"newsletter\". Choose one of: lead_step, new_lead, deal, booking, event_signup, check_in, check_in_back, meeting_answer, task_day, booking_change, event_sign_off, renewal_mark, member_tag.");
        (await Refused(new { change = "lead_step", values = new { status = "Lost" } })).Should().Contain("\"id\"");
        (await Refused(new { change = "new_lead", id = lead, values = new { name = "X", status = "New" } })).Should().Contain("takes no \"id\"");
        (await Refused(new { change = "lead_step", id = lead })).Should().Contain("\"values\"");
        (await Refused(new { change = "lead_step", id = lead, values = new { pipelineState = 7 } })).Should().Contain("\"values\"");
        (await Refused(new { change = "new_lead", values = new { status = "New" } })).Should().Contain("\"values\"");
        (await Refused(new { change = "new_lead", values = new { name = "", status = "New" } })).Should().Contain("Name");
        (await Refused(new { change = "meeting_answer", id = lead, values = new { answer = "perhaps" } }, "unknown_choice")).Should().Contain("approve, decline");
    });

    [Fact]
    public async Task OnlyWhoMayMakeTheChangeMayAsk()
    {
        await using var team = await OpenAsync();
        await StatusesAsync(team);
        var lead = await LeadAsync(team, "Ueli Örtli", "ueli@example.com");
        await RulesAsync(team, Rule("After the first call", "lead.status_changed", null, Email("Good to talk")));
        var step = new { pipelineState = """{"outreachStatus":"contacted"}""" };

        // Claude, let in to read only, may ask what the rep may do; for somebody who may only read there is nothing to ask.
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org);
        Rules(await EffectsAsync(claude, "lead_step", lead, step)).Should().Equal(Rules(await EffectsAsync(team.Rep, "lead_step", lead, step)));
        (await team.Reader.PostAsync("/api/assistant/look/effects", Body(new { change = "lead_step", id = lead, values = step }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        await team.App.ChangeAsync(db => db.Organizations.Single().SalesModuleOff = true);
        await RefusedAlikeAsync(team.Rep, "lead_step", lead, step, HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(team.Rep, "deal", null, new { name = "Birthday" }, HttpStatusCode.Forbidden);
    }

    /// <summary>What Claude may not do at the club, and what the person may not, is said when it asks: nobody reads a question about it.</summary>
    [Fact]
    public async Task WhatIsRefusedAtTheClubIsSaidBeforeAnybodyIsAsked()
    {
        await using var team = await OpenAsync();
        var member = await IdAsync(team.Owner.PostAsync("/api/members", Body(new { firstName = "Clara", lastName = "Keller", email = "clara@example.com", tier = "Gold", status = "Active" })));
        var library = await IdAsync(team.Owner.PostAsync("/api/resources", Body(new { name = "Library", kind = "Meeting", capacity = 4, depositAmount = 20 })));
        var today = DateTime.UtcNow.Date;
        Task<Guid> EventAsync(int day, string status) => IdAsync(team.Owner.PostAsync("/api/events", Body(new { name = "Gala", startAtUtc = today.AddDays(day), endAtUtc = today.AddDays(day).AddHours(3), status })));
        object Booking(int day, string? deposit = null) => new { resourceId = library, memberId = member, partySize = 2, startAtUtc = today.AddDays(day), endAtUtc = today.AddDays(day).AddHours(2), deposit };
        var (claude, reps) = (await team.App.ClaudeAsync(team.Owner, team.Org, "change"), await team.App.ClaudeAsync(team.Rep, team.Org, "change"));
        var (booking, place, gala) = (Guid.NewGuid(), new { memberId = member }, await EventAsync(9, "Published"));
        var renewal = new { memberId = member, source = "membership", endsAtUtc = today, stage = "contacted" };
        await IdAsync(team.Owner.PostAsync("/api/tags", Body(new { name = "VIP" })));

        await RefusedAlikeAsync(claude, "booking", null, Booking(-9), HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(claude, "booking", null, Booking(9, "waive"), HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(claude, "check_in", null, new { memberId = member, notes = "In a bad mood" }, HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(claude, "check_in", null, new { memberId = member, venue = "Garage" }, HttpStatusCode.BadRequest);
        await RefusedAlikeAsync(claude, "booking_change", booking, new { notes = "By the window" }, HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(claude, "event_sign_off", gala, new { status = "CheckedIn" }, HttpStatusCode.Forbidden);
        await RefusedAlikeAsync(claude, "renewal_mark", null, new { renewal.memberId, renewal.source, renewal.endsAtUtc, stage = "renewed" }, HttpStatusCode.Forbidden);
        foreach (var closed in new[] { await EventAsync(9, "Draft"), await EventAsync(-9, "Published") })
        {
            await RefusedAlikeAsync(claude, "event_signup", closed, place, HttpStatusCode.Forbidden);
            await RefusedAlikeAsync(claude, "event_sign_off", closed, new { status = "Cancelled" }, HttpStatusCode.Forbidden);
        }

        // A sales rep neither books nor keeps the members, and nothing follows by itself for whoever does.
        foreach (var (change, id, values) in new (string, Guid?, object)[]
        {
            ("booking_change", booking, new { status = "Cancelled" }), ("event_sign_off", gala, new { status = "Cancelled" }), ("renewal_mark", null, renewal), ("member_tag", member, new { }),
        })
        {
            foreach (var refused in new[] { await reps.PostAsync("/api/assistant/look/effects", Body(new { change, id, values })), await MakeAsync(reps, change, id, values) })
            {
                refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, change);
                (await refused.Content.ReadAsStringAsync()).Should().Contain("Your role here does not let you");
            }
            (await EffectsAsync(claude, change, id, values)).ToString().Should().Be("""{"statusBefore":null,"statusAfter":null,"rules":[],"tells":[],"also":[],"sendsEmail":false}""");
        }
    }

    // ── asking, changing, comparing ──────────────────────────────────────────

    private static Task<JsonElement> EffectsAsync(HttpClient who, string change, Guid? id, object values) => LookAsync(who, "effects", new { change, id, values });

    /// <summary>The change itself, at its own address.</summary>
    private static Task<HttpResponseMessage> MakeAsync(HttpClient who, string change, Guid? id, object values) => change switch
    {
        "lead_step" => who.PutAsync($"/api/leads/{id}", Body(values)),
        "new_lead" => who.PostAsync("/api/leads", Body(values)),
        "deal" => id == null ? who.PostAsync("/api/deals", Body(values)) : who.PutAsync($"/api/deals/{id}", Body(values)),
        "booking" => who.PostAsync("/api/reservations", Body(values)),
        "booking_change" => who.PutAsync($"/api/reservations/{id}", Body(values)),
        "event_signup" => who.PostAsync($"/api/events/{id}/attendees", Body(values)),
        "event_sign_off" => who.PutAsync($"/api/events/{id}/attendees/{Guid.NewGuid()}", Body(values)),
        "check_in" => who.PostAsync("/api/visits", Body(values)),
        "check_in_back" => who.PostAsync($"/api/visits/{id}/take-back", null),
        "renewal_mark" => who.PostAsync("/api/renewals/stage", Body(values)),
        "member_tag" => who.PostAsync("/api/assistant/tags", Body(new { record = new { kind = "member", id }, add = new[] { "VIP" } })),
        "meeting_answer" => who.PostAsync($"/api/leads/meetings/{id}/{JsonSerializer.SerializeToElement(values).GetProperty("answer").GetString()}", null),
        _ => id == null ? who.PostAsync("/api/tasks", Body(values)) : who.PutAsync($"/api/tasks/{id}", Body(values)),
    };

    /// <summary>Asks, makes the change, lets the rules finish, and finds each of them to have done what was said; asking has changed nothing.</summary>
    private async Task<JsonElement> ComesTrueAsync(ClubTeam team, HttpClient who, string change, Guid? id, object values)
    {
        var before = await EverythingAsync(team);
        var said = await EffectsAsync(who, change, id, values);
        (await EverythingAsync(team)).Should().Equal(before, "asking changes nothing");

        var ran = await team.App.Services.Read(db => db.AutomationRuns.Select(r => r.Id).ToHashSet());
        var now = _clock.GetUtcNow().UtcDateTime;
        var made = await MakeAsync(who, change, id, values);
        made.IsSuccessStatusCode.Should().BeTrue($"{change}: {await made.Content.ReadAsStringAsync()}");
        if (change == "task_day")
            await new TaskReminderBackgroundService(team.App.Services.GetRequiredService<IServiceScopeFactory>(), NullLogger<TaskReminderBackgroundService>.Instance).ProcessRemindersAsync(default);
        await FinishAsync(team);

        var came = await team.App.Services.Read(db => Done(db, ran));
        var foretold = said.GetProperty("rules").EnumerateArray().ToList();
        foretold.Select(r => r.GetProperty("name").GetString()).Should().BeEquivalentTo(came.Keys, "these rules did something");
        foreach (var rule in foretold)
        {
            var (steps, did) = (Steps(rule).ToList(), came[rule.GetProperty("name").GetString()!]);
            // Of two sides of a branch decided later only one comes.
            if (steps.Any(s => Text(s, "only")?.StartsWith("if ") == true)) steps.RemoveAll(s => Text(s, "only")?.StartsWith("unless ") == true);
            steps.Select(s => Step(Text(s, "do"), Text(s, "what"), Text(s, "who") ?? did.Worker)).Should().Equal(did.Steps.Select(s => s.What));
            steps.Select(s => Text(s, "at") is null ? now : s.GetProperty("at").GetDateTime()).Zip(did.Steps).Should().OnlyContain(x => (x.First - x.Second.AtUtc).Duration() < TimeSpan.FromSeconds(1), "each comes when it was said to");
            rule.GetProperty("writesToPerson").GetBoolean().Should().Be(did.Wrote);
            // Two colleagues can have one name, and whoever asks is told "you" by the id.
            var people = await team.App.Services.Read(db => db.Users.ToDictionary(u => u.Id.ToString(), u => u.Name));
            steps.Where(s => Text(s, "do") is "task" or "tell" or "assign" && Text(s, "who") != null).Should().OnlyContain(s => people[Text(s, "whoId")!] == Text(s, "who"));
            steps.Where(s => Text(s, "do") is "email" or "sequence").Should().OnlyContain(s => Text(s, "whoId") == null, "it goes to the lead or the member");
        }
        return said;
    }

    /// <summary>Moves the clock on to each moment a rule waits for, and back again.</summary>
    private async Task FinishAsync(ClubTeam team)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        while (await team.App.Services.Read(db => db.AutomationRuns.Where(r => r.Status == AutomationRunStatuses.Waiting).Min(r => r.NextAttemptAtUtc)) is DateTime next)
        {
            _clock.Set(next);
            await team.App.Services.GetRequiredService<AutomationRunner>().RunDueAsync();
        }
        _clock.Set(now);
    }

    /// <summary>What each rule that has run since has really done, read from what it made, in the words of the answer; and who works its lead now.</summary>
    private static Dictionary<string, (List<(string What, DateTime AtUtc)> Steps, bool Wrote, string? Worker)> Done(AppDbContext db, HashSet<Guid> before)
    {
        string Person(Guid id) => db.Users.Single(u => u.Id == id).Name!;
        string What(AutomationRun run, AutomationRunStep step)
        {
            switch (step.StepType)
            {
                case "create_task":
                    var task = db.TaskItems.Single(t => t.Id == step.TaskId);
                    return Step("task", task.Title, Person(task.AssigneeId ?? task.UserId));
                case "send_email":
                    var email = db.OutboundMessages.Single(m => m.Id == step.OutboundMessageId);
                    return Step("email", email.Subject, email.RecipientName);
                case "notify":
                    return Step("tell", null, Person(db.Notifications.Single(n => n.SourceKey == $"auto:{run.Id}:{step.Path}").UserId));
                case "assign":
                    return Step("assign", null, Person((db.Leads.SingleOrDefault(l => l.Id == run.LeadId)?.AssignedToUserId ?? db.Deals.SingleOrDefault(d => d.Id == run.DealId)?.AssigneeId)!.Value));
                default:
                    var enrolled = db.OutreachEnrollments.Single(e => e.TargetId == run.LeadId);
                    return Step("sequence", db.OutreachSequences.Single(s => s.Id == enrolled.SequenceId).Name, enrolled.TargetName);
            }
        }
        return db.AutomationRuns.AsEnumerable().Where(r => !before.Contains(r.Id)).ToList()
            .Select(run => (Run: run, Steps: db.AutomationRunSteps.Where(s => s.RunId == run.Id && s.Outcome == "done" && s.StepType != "wait" && s.StepType != "branch")
                .OrderBy(s => s.AtUtc).ToList().OrderBy(s => s.Path, StringComparer.Ordinal).ToList()))
            .Where(r => r.Steps.Count > 0)
            .ToDictionary(r => r.Run.RuleName, r => (
                r.Steps.Select(s => (What(r.Run, s), s.AtUtc)).ToList(),
                r.Steps.Any(s => s.StepType is "send_email" or "add_to_sequence"),
                db.Leads.Where(l => l.Id == r.Run.LeadId).ToList().Select(l => Person(l.AssignedToUserId ?? l.UserId)).SingleOrDefault()));
    }

    /// <summary>What the change itself would be refused with is said when it is asked about, in the same words.</summary>
    private static async Task RefusedAlikeAsync(HttpClient who, string change, Guid? id, object values, HttpStatusCode? status = null)
    {
        var said = await who.PostAsync("/api/assistant/look/effects", Body(new { change, id, values }));
        var made = await MakeAsync(who, change, id, values);
        said.IsSuccessStatusCode.Should().BeFalse(change);
        (said.StatusCode, await Words(said)).Should().Be((made.StatusCode, await Words(made)));
        if (status != null) said.StatusCode.Should().Be(status);

        static async Task<string> Words(HttpResponseMessage res) =>
            JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement is var problem && problem.TryGetProperty("detail", out var detail) ? detail.GetString()! : problem.ToString();
    }

    /// <summary>Every value of every row there is.</summary>
    private static Task<List<string>> EverythingAsync(ClubTeam team) => team.App.Services.Read(db =>
    {
        var set = typeof(AppDbContext).GetMethod(nameof(AppDbContext.Set), Type.EmptyTypes)!;
        return db.Model.GetEntityTypes().Where(t => !t.HasSharedClrType && !t.IsOwned())
            .SelectMany(t => ((IQueryable<object>)set.MakeGenericMethod(t.ClrType).Invoke(db, null)!).ToList())
            .Select(row => row.GetType().Name + string.Join('|', db.Entry(row).Properties.Select(p => p.CurrentValue)))
            .Order(StringComparer.Ordinal).ToList();
    });

    // ── rules and records ────────────────────────────────────────────────────

    private static object Rule(string name, string trigger, object? conditions, params object[] actions) => new { name, trigger, conditions, actions };
    private static object If(string field, string op, string? value = null) => new { match = "all", conditions = new[] { new { field, op, value } } };
    private static object ToDo(string title) => new { type = "create_task", config = new { title } };
    private static object Email(string subject) => new { type = "send_email", config = new { subject, body = "Dear {{firstName}}" } };
    private static object Email(string subject, string purpose) => new { type = "send_email", config = new { subject, body = "Dear {{firstName}}", purpose } };
    private static object Tell(Guid userId) => new { type = "notify", config = new { userId, message = "Look at this" } };
    private static object Assign(Guid userId) => new { type = "assign", config = new { userId } };
    private static object Wait(int days) => new { type = "wait", config = new { amount = $"{days}", unit = "days" } };
    private static object Until(string date, int days) => new { type = "wait", config = new { mode = "until", date, offsetAmount = $"{days}", offsetUnit = "days" } };
    private static object Branch(object condition, object[] then, object[] otherwise) => new Dictionary<string, object> { ["type"] = "branch", ["condition"] = condition, ["then"] = then, ["else"] = otherwise };

    /// <summary>These are the workspace's rules, and no others.</summary>
    private static async Task RulesAsync(ClubTeam team, params object[] rules)
    {
        await team.App.ChangeAsync(db => db.AutomationRules.RemoveRange(db.AutomationRules));
        foreach (var rule in rules) await IdAsync(team.Owner.PostAsync("/api/automations", Body(rule)));
    }

    private static Task<Guid> OutreachAsync(ClubTeam team) => IdAsync(team.Owner.PostAsync("/api/sequences", Body(new
    {
        name = "Outreach", status = "active", steps = new[] { new { type = "email", dayOffset = 0, subject = "Hello", body = "Dear {{firstName}}" } },
    })));

    private static async Task<Guid> LeadAsync(ClubTeam team, string name, string email)
    {
        var id = Guid.NewGuid();
        await team.App.ChangeAsync(db => db.Leads.Add(new Lead
        {
            Id = id, OrganizationId = team.Org, UserId = team.OwnerId, AssignedToUserId = team.RepId, Name = name, Email = email, Status = "New", CreatedAtUtc = DateTime.UtcNow,
        }));
        return id;
    }

    private static Task<string> LeadStatusAsync(ClubTeam team, Guid id) => team.App.Services.Read(db => db.Leads.Single(l => l.Id == id).Status);

    private static Task<List<string>> BellsAsync(ClubTeam team, Guid person) =>
        team.App.Services.Read(db => db.Notifications.Where(n => n.UserId == person).AsEnumerable().Select(n => $"{n.Title} {n.Message}").ToList());

    private static async Task<Guid> IdAsync(Task<HttpResponseMessage> making)
    {
        using var made = await ClaudeDoor.JsonAsync(await making);
        return made.RootElement.GetProperty("id").GetGuid();
    }

    private static (string? Before, string? After) Statuses(JsonElement said) => (said.GetProperty("statusBefore").GetString(), said.GetProperty("statusAfter").GetString());
    private static IEnumerable<JsonElement> Steps(JsonElement rule) => rule.GetProperty("steps").EnumerateArray();
    private static string? Text(JsonElement of, string field) => of.GetProperty(field).ValueKind == JsonValueKind.Null ? null : of.GetProperty(field).ToString();
    private static string Step(string? act, string? what, string? who) => $"{act}{(what == null ? "" : $" {what}")} > {who ?? "whoever works it"}";
    private static IEnumerable<string> Rules(JsonElement said) => said.GetProperty("rules").EnumerateArray().Select(r => $"{Text(r, "name")}: " + string.Join("; ",
        Steps(r).Select(s => Step(Text(s, "do"), Text(s, "what"), Text(s, "who")) + (Text(s, "only") is { } only ? $" ({only})" : ""))));
    private static IEnumerable<string> Tells(JsonElement said) => said.GetProperty("tells").EnumerateArray().Select(t => t.GetString()!);
    private static IEnumerable<string> Also(JsonElement said) => said.GetProperty("also").EnumerateArray().Select(a => string.Join(' ',
        new[] { Text(a, "what"), Text(a, "who"), a.GetProperty("amount").ValueKind == JsonValueKind.Null ? null : $"{a.GetProperty("amount").GetDecimal():0.##}", Text(a, "currency"), Text(a, "at") }.OfType<string>()));
}
