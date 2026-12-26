using System.Net;
using System.Text;
using System.Text.Json;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.ClubTeam;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What Claude changes for a person: tasks, leads, deals, contacts, companies, notes, answers to meetings and tags. It
/// stands in the history under their name with "(Claude)" after it, and what stays in the app is refused in words.
/// </summary>
public class AssistantWorkChangesTests
{
    private const string Closed = "SECRET: she owes CHF 900";

    // ── tasks ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ATaskIsFinishedMovedHandedOverAndCommentedOn_AndItsTextIsNeverSaid()
    {
        await using var team = await OpenAsync();
        var task = Guid.NewGuid();
        await team.App.ChangeAsync(db => db.TaskItems.Add(new TaskItem
        {
            Id = task, OrganizationId = team.Org, UserId = team.OwnerId, AssigneeId = team.RepId, Title = "Call Clara", Description = Closed, Notes = Closed,
            DueDateUtc = new DateTime(2099, 5, 4, 0, 0, 0, DateTimeKind.Utc), Recurrence = "weekly", CreatedAtUtc = DateTime.UtcNow,
        }));
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        var before = await SaidAsync(claude.GetAsync($"/api/tasks/{task}"));
        var moved = await SaidAsync(claude.PutAsync($"/api/tasks/{task}", Body(new { dueDateUtc = "2099-05-06T00:00:00Z", priority = "high" })));
        (moved.GetProperty("dueDateUtc").GetDateTime(), moved.GetProperty("priority").GetString()).Should().Be((new DateTime(2099, 5, 6), "high"));
        await SaidAsync(claude.PutAsync($"/api/tasks/{task}", Body(new { dueDateUtc = before.GetProperty("dueDateUtc"), priority = before.GetProperty("priority") })));
        (await SaidAsync(claude.PutAsync($"/api/tasks/{task}", Body(new { assigneeId = team.OwnerId })))).GetProperty("assigneeName").GetString().Should().Be("Olga Owner");
        (await SaidAsync(claude.PostAsync($"/api/tasks/{task}/comments", Body(new { body = "She called back" })))).GetProperty("authorName").GetString().Should().Be("René Rep");
        (await SaidAsync(claude.PutAsync($"/api/tasks/{task}", Body(new { status = "completed" })))).GetProperty("status").GetString().Should().Be("completed");

        (await team.App.Services.Read(db => db.TaskItems.OrderBy(t => t.CreatedAtUtc).Select(t => $"{t.Title}, {t.DueDateUtc:yyyy-MM-dd}, {t.Status}, {t.Description}").ToList()))
            .Should().Equal($"Call Clara, 2099-05-04, Completed, {Closed}", $"Call Clara, 2099-05-11, Todo, {Closed}");
        (await team.App.Services.Read(db => db.Notifications.Count(n => n.UserId == team.OwnerId && (n.Title + n.Message).Contains("Call Clara")))).Should().BeGreaterThan(1, "she is given the task, and somebody comments on it");
        (await HistoryAsync(team, task)).Should().OnlyContain(line => line.StartsWith("René Rep (Claude): ")).And.Contain("René Rep (Claude): Comment added");
        await SaidAsync(claude.GetAsync("/api/tasks"));
        (await (await team.Rep.PutAsync($"/api/tasks/{task}", Body(new { priority = "low" }))).Content.ReadAsStringAsync()).Should().Contain(Closed, "the app shows it as before");
    }

    [Fact]
    public async Task WhatATaskSaysIsNotWrittenOver_AndAnUnknownWordIsRefused()
    {
        await using var team = await OpenAsync();
        var task = Guid.NewGuid();
        await team.App.ChangeAsync(db => db.TaskItems.Add(new TaskItem { Id = task, OrganizationId = team.Org, UserId = team.OwnerId, Title = "Call Clara", Description = Closed, CreatedAtUtc = DateTime.UtcNow }));
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        foreach (var text in new object[] { new { description = "" }, new { notes = "Paid", title = "Call Clara again" } })
            await (await claude.PutAsync($"/api/tasks/{task}", Body(text))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        foreach (var word in new object[] { new { status = "finished" }, new { priority = "urgent" } })
            (await claude.PutAsync($"/api/tasks/{task}", Body(word))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await team.App.Services.Read(db => db.TaskItems.Select(t => $"{t.Title}, {t.Status}, {t.Priority}, {t.Description}").Single())).Should().Be($"Call Clara, Todo, None, {Closed}");
    }

    // ── leads ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("""{"contractStatus":"yes"}""", HttpStatusCode.Forbidden, "not_for_assistant")]
    [InlineData("""{"outreachStatus":"contacted","depositStatus":"paid"}""", HttpStatusCode.Forbidden, "not_for_assistant")]
    [InlineData("""{"rejectionReason":"no_capacity"}""", HttpStatusCode.Forbidden, "not_for_assistant")]
    [InlineData("""{"OutreachStatus":"contacted"}""", HttpStatusCode.Forbidden, "not_for_assistant")]
    [InlineData("""{"outreachStatus":"called"}""", HttpStatusCode.BadRequest, "unknown_choice")]
    [InlineData("""{"stillInterested":false,"dropoutReason":"rude"}""", HttpStatusCode.BadRequest, "unknown_choice")]
    [InlineData("""{"stillInterested":"no"}""", HttpStatusCode.BadRequest, "invalid")]
    [InlineData("""{"meetingDate":"next week"}""", HttpStatusCode.BadRequest, "invalid")]
    [InlineData("""{"stillInterested":false}""", HttpStatusCode.BadRequest, "invalid")]
    [InlineData("""{"contactOutcome":"not_interested","dropoutReason":"other"}""", HttpStatusCode.BadRequest, "invalid")]
    [InlineData("", HttpStatusCode.BadRequest, "invalid")]
    public async Task OfALeadsTracker_ClaudeRecordsTheFirstSteps_AndNoWordItDoesNotHave(string step, HttpStatusCode status, string errorType)
    {
        await using var team = await OpenAsync();
        var lead = await LeadAsync(team, "Ueli Örtli", """{"outreachStatus":"attempted_no_answer"}""");
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        await (await claude.PutAsync($"/api/leads/{lead}", Body(new { pipelineState = step }))).ShouldBeRefusedAsync(status, errorType, step);
        await (await claude.PostAsync("/api/leads", Body(new { name = "Vera", email = "vera@example.com", status = "New", pipelineState = step }))).ShouldBeRefusedAsync(status, errorType, step);
        await (await claude.PostAsync("/api/assistant/look/effects", Body(new { change = "lead_step", id = lead, values = new { pipelineState = step } }))).ShouldBeRefusedAsync(status, errorType, "the question says it too");

        (await team.App.Services.Read(db => db.Leads.Select(l => l.PipelineState).Single())).Should().Be("""{"outreachStatus":"attempted_no_answer"}""");
    }

    [Fact]
    public async Task AStepIsRecorded_AndTakenBackWithTheOldStatus()
    {
        await using var team = await OpenAsync();
        await StatusesAsync(team);
        var lead = await LeadAsync(team, "Ueli Örtli", status: "Contract Pending");
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");
        Task<string> StandsAsync() => team.App.Services.Read(db => db.Leads.Select(l => l.Status + " " + l.PipelineState).Single());

        var lost = await SaidAsync(claude.PutAsync($"/api/leads/{lead}", Body(new { pipelineState = """{"contactOutcome":"not_interested","dropoutReason":"location_too_far","dropoutReasonPhase":1}""" })));
        lost.GetProperty("status").GetString().Should().Be("Lost / Not Interested");

        await SaidAsync(claude.PutAsync($"/api/leads/{lead}", Body(new { status = "Contract Pending", version = lost.GetProperty("version"), pipelineState = """{"contactOutcome":null,"dropoutReason":null,"dropoutReasonPhase":null}""" })));
        (await StandsAsync()).Should().Be("Contract Pending {}");
        (await team.App.Services.Read(db => db.Leads.Select(l => l.LeadStatusId).Single())).Should().BeNull("a rule about lost leads would still find it by the id");
        (await HistoryAsync(team, lead)).Should().NotBeEmpty().And.OnlyContain(line => line.StartsWith("René Rep (Claude): "));

        (await claude.PutAsync($"/api/leads/{lead}", Body(new { phone = "+41 44 000 00 00", version = lost.GetProperty("version") }))).StatusCode.Should().Be(HttpStatusCode.Conflict, "it changed since");
    }

    [Fact]
    public async Task ALeadIsMadeOnce_AndHandedToAColleagueWhoHearsOfIt()
    {
        await using var team = await OpenAsync();
        await StatusesAsync(team);
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");
        var anna = new { name = "Anna Alder", email = "anna@example.com", status = "New" };

        var lead = (await SaidAsync(claude.PostAsync("/api/leads", Body(anna)))).GetProperty("id").GetGuid();
        (await claude.PostAsync("/api/leads", Body(anna))).StatusCode.Should().Be(HttpStatusCode.Conflict, "there is one with this address");
        (await SaidAsync(claude.PutAsync($"/api/leads/{lead}/assign", Body(new { assignedToUserId = team.OwnerId })))).GetProperty("assignedToName").GetString().Should().Be("Olga Owner");

        (await team.App.Services.Read(db => db.Notifications.Count(n => n.UserId == team.OwnerId && (n.Title + n.Message).Contains("Anna Alder")))).Should().Be(1);
        (await claude.PutAsync($"/api/leads/{lead}/assign", Body(new { assignedToUserId = Guid.NewGuid() }))).IsSuccessStatusCode.Should().BeFalse("only a colleague can have it");
    }

    // ── deals, contacts, companies ───────────────────────────────────────────

    [Fact]
    public async Task ADealMovesAndCloses_AndWhoMaySeeItStaysInTheApp()
    {
        await using var team = await OpenAsync();
        var (enquiry, signed) = (Guid.NewGuid(), Guid.NewGuid());
        var secret = Guid.NewGuid();
        await team.App.ChangeAsync(db =>
        {
            var pipeline = new Pipeline { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = "Memberships" };
            db.Pipelines.Add(pipeline);
            db.DealStages.AddRange(
                new DealStage { Id = enquiry, PipelineId = pipeline.Id, Name = "Enquiry", DisplayOrder = 1 },
                new DealStage { Id = signed, PipelineId = pipeline.Id, Name = "Signed", DisplayOrder = 2, IsWon = true });
            db.Deals.Add(new Deal { Id = secret, OrganizationId = team.Org, UserId = team.OwnerId, Name = "The founder's secret", Value = "", IsPrivate = true, CreatedAtUtc = DateTime.UtcNow });
        });
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        var made = await SaidAsync(claude.PostAsync("/api/deals", Body(new { name = "Alpine wedding", amount = 2000, currency = "CHF", dealStageId = enquiry })));
        var deal = made.GetProperty("id").GetGuid();
        var won = await SaidAsync(claude.PutAsync($"/api/deals/{deal}", Body(new { isWon = true, closedReason = "The terrace", version = made.GetProperty("version") })));

        (won.GetProperty("dealStageName").GetString(), won.GetProperty("isWon").GetBoolean()).Should().Be(("Signed", true));
        (await claude.PutAsync($"/api/deals/{deal}", Body(new { amount = 1, version = made.GetProperty("version") }))).StatusCode.Should().Be(HttpStatusCode.Conflict, "it changed since");
        foreach (var who in new object[] { new { isPrivate = true }, new { isPrivate = false, amount = 1 }, new { teamId = Guid.NewGuid() } })
            await (await claude.PutAsync($"/api/deals/{deal}", Body(who))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        (await claude.PutAsync($"/api/deals/{secret}", Body(new { amount = 1 }))).StatusCode.Should().Be(HttpStatusCode.NotFound, "it is not the rep's to see");
        (await team.App.Services.Read(db => db.Deals.Where(d => d.Id == deal).Select(d => $"{d.Amount:0} {d.IsPrivate}").Single())).Should().Be("2000 False");
        (await HistoryAsync(team, deal)).Should().NotBeEmpty().And.OnlyContain(line => line.StartsWith("René Rep (Claude): "));
    }

    [Fact]
    public async Task ContactsAndCompaniesAreMadeAndPutRight_AndNobodyIsOpenedToEmailsAgain()
    {
        await using var team = await OpenAsync();
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        var company = await SaidAsync(claude.PostAsync("/api/companies", Body(new { name = "Alpine Tours" })));
        var contact = await SaidAsync(claude.PostAsync("/api/contacts", Body(new { name = "Anna Alder", email = "anna@example.com", companyId = company.GetProperty("id") })));
        var (companyAt, contactAt) = ($"/api/companies/{company.GetProperty("id")}", $"/api/contacts/{contact.GetProperty("id")}");
        (await claude.PostAsync("/api/companies", Body(new { name = "alpine tours" }))).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await claude.PostAsync("/api/contacts", Body(new { name = "Anna", email = "ANNA@example.com" }))).StatusCode.Should().Be(HttpStatusCode.Conflict);

        (await SaidAsync(claude.PutAsync(companyAt, Body(new { location = "Zug" })))).GetProperty("location").GetString().Should().Be("Zug");
        (await SaidAsync(claude.GetAsync(companyAt))).GetProperty("location").GetString().Should().Be("Zug");
        (await claude.PutAsync(companyAt, Body(new { location = "Baar", version = company.GetProperty("version") }))).StatusCode.Should().Be(HttpStatusCode.Conflict, "it changed since");
        (await SaidAsync(claude.PutAsync(contactAt, Body(new { phone = "+41 44 000 00 00", doNotContact = true })))).GetProperty("doNotContact").GetBoolean().Should().BeTrue();
        await (await claude.PutAsync(contactAt, Body(new { doNotContact = false }))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");

        (await team.App.Services.Read(db => db.Contacts.Single().DoNotContact)).Should().BeTrue();
        (await SaidAsync(team.Rep.PutAsync(contactAt, Body(new { doNotContact = false })))).GetProperty("doNotContact").GetBoolean().Should().BeFalse("the person may, in the app");
    }

    // ── notes, meetings, emails sent by themselves ───────────────────────────

    [Fact]
    public async Task OnesOwnNoteIsPutRight_AndNobodyElses()
    {
        await using var team = await OpenAsync();
        var lead = await LeadAsync(team, "Ueli Örtli");
        async Task<string> NoteAsync(HttpClient who, string subject) =>
            $"/api/activities/{(await SaidAsync(who.PostAsync("/api/activities", Body(new { type = "note", subject, leadId = lead })))).GetProperty("id")}";
        var (own, olgas) = (await NoteAsync(team.Rep, "He called"), await NoteAsync(team.Owner, "He is a friend of mine"));
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        (await SaidAsync(claude.PutAsync(own, Body(new { subject = "He wrote" })))).GetProperty("subject").GetString().Should().Be("He wrote");
        await (await claude.PutAsync(olgas, Body(new { subject = "He is no friend" }))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");

        (await team.App.Services.Read(db => db.Activities.Where(a => a.Type == "note").Select(a => a.Subject).ToList())).Should().BeEquivalentTo("He wrote", "He is a friend of mine");
        (await HistoryAsync(team, lead)).Should().Contain("René Rep (Claude): Note changed");
        (await team.Rep.PutAsync(olgas, Body(new { subject = "A friend of Olga's" }))).StatusCode.Should().Be(HttpStatusCode.OK, "the app lets a colleague");
    }

    [Fact]
    public async Task AMeetingIsAnsweredOnce_AndItsHistorySaysThroughWhom()
    {
        await using var team = await OpenAsync(new SsoApp().WithWebHostBuilder(host => host.ConfigureTestServices(s => s.AddScoped<IWebhookTransport, AssistantEffectsTests.Website>())));
        (await team.Owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = "https://club.example.com/hooks", defaultLanguage = "en" }))).EnsureSuccessStatusCode();
        (await team.Owner.PostAsync("/api/onboarding/settings/secret", null)).EnsureSuccessStatusCode();
        var (lead, tour) = (await LeadAsync(team, "Franz Frei"), Guid.NewGuid());
        await team.App.ChangeAsync(db => db.MeetingBookings.Add(new MeetingBooking
        {
            Id = tour, OrganizationId = team.Org, LeadId = lead, BookingId = "7", StartsAtUtc = DateTime.UtcNow.AddDays(5), Status = MeetingBookingStatuses.Requested, CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow,
        }));
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        var approved = await SaidAsync(claude.PostAsync($"/api/leads/meetings/{tour}/approve", null));

        (approved.GetProperty("meeting").GetProperty("status").GetString(), approved.GetProperty("emailed").GetBoolean(), approved.GetProperty("already").GetBoolean()).Should().Be(("booked", true, false));
        (await SaidAsync(claude.PostAsync($"/api/leads/meetings/{tour}/approve", null))).GetProperty("already").GetBoolean().Should().BeTrue("nothing happens the second time");
        (await claude.PostAsync($"/api/leads/meetings/{tour}/decline", null)).IsSuccessStatusCode.Should().BeFalse("it cannot be taken back");
        (await HistoryAsync(team, lead)).Where(line => line.Contains("Meeting ")).Should().Equal("René Rep (Claude): Meeting approved");
    }

    [Fact]
    public async Task TheEmailsToOnePersonAreHeldAndGoOn()
    {
        await using var team = await OpenAsync();
        var lead = await LeadAsync(team, "Ueli Örtli");
        var sequence = (await SaidAsync(team.Owner.PostAsync("/api/sequences", Body(new { name = "Outreach", status = "active", steps = new[] { new { type = "email", dayOffset = 3, subject = "Hello", body = "Dear {{firstName}}" } } })))).GetProperty("id").GetGuid();
        await SaidAsync(team.Owner.PostAsync("/api/sequences/enroll", Body(new { sequenceId = sequence, targetType = "lead", targetId = lead, targetName = "Ueli Örtli", targetEmail = "ueli@example.com" })));
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");
        async Task<JsonElement> StandsAsync() => (await LookAsync(claude, "work", new { what = "sequences", record = new { kind = "lead", id = lead } })).GetProperty("items").EnumerateArray().Single();

        var at = $"/api/sequences/enrollments/{(await StandsAsync()).GetProperty("id")}";
        foreach (var status in new[] { "paused", "active" })
        {
            (await claude.PatchAsync(at, Body(new { status }))).StatusCode.Should().Be(HttpStatusCode.NoContent);
            (await StandsAsync()).GetProperty("status").GetString().Should().Be(status);
        }
        (await claude.PatchAsync(at, Body(new { status = "completed" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await StandsAsync()).GetProperty("status").GetString().Should().Be("active");
        (await HistoryAsync(team, lead)).Should().Equal("René Rep (Claude): Sequence paused", "René Rep (Claude): Sequence continued");
    }

    // ── tags ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TagsGoOnAndComeOff_AndTheOthersStay()
    {
        await using var team = await OpenAsync();
        var lead = await LeadAsync(team, "Ueli Örtli");
        foreach (var name in new[] { "VIP", "Précieux", "Press" }) await SaidAsync(team.Owner.PostAsync("/api/tags", Body(new { name })));
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");
        async Task<string> TagAsync(HttpClient who, string[]? add, string[]? remove)
        {
            var said = await SaidAsync(who.PostAsync("/api/assistant/tags", Body(new { record = new { kind = "lead", id = lead }, add, remove })));
            return string.Join(" | ", new[] { "tags", "added", "removed" }.Select(list => string.Join(", ", said.GetProperty(list).EnumerateArray().Select(t => t.GetString()))));
        }

        (await TagAsync(claude, ["vip", "Press"], null)).Should().Be("Press, VIP | Press, VIP | ");
        (await TagAsync(claude, ["precieux", "VIP"], ["Press"])).Should().Be("Précieux, VIP | Précieux | Press", "she had one of them before");
        (await TagAsync(claude, ["VIP"], ["Press"])).Should().Be("Précieux, VIP |  | ", "nothing changes");
        (await TagAsync(team.Rep, null, ["VIP"])).Should().Be("Précieux |  | VIP", "it works in the app's own session too");

        (await HistoryAsync(team, lead)).Should().Equal("René Rep (Claude): Tags put on: Press, VIP", "René Rep (Claude): Tags put on: Précieux", "René Rep (Claude): Tags taken off: Press");
    }

    [Fact]
    public async Task ATagIsNeverInvented_AndGoesOnlyWhereThePersonMayPutIt()
    {
        await using var team = await OpenAsync();
        var (lead, member, secret) = (await LeadAsync(team, "Ueli Örtli"), Guid.NewGuid(), Guid.NewGuid());
        await team.App.ChangeAsync(db =>
        {
            db.ClubMembers.Add(new ClubMember { Id = member, OrganizationId = team.Org, OwnerUserId = team.OwnerId, FirstName = "Clara", LastName = "Keller", Email = "clara@example.com", JoinedAtUtc = DateTime.UtcNow });
            db.Deals.Add(new Deal { Id = secret, OrganizationId = team.Org, UserId = team.OwnerId, Name = "The founder's secret", Value = "", IsPrivate = true, CreatedAtUtc = DateTime.UtcNow });
        });
        await SaidAsync(team.Owner.PostAsync("/api/tags", Body(new { name = "VIP" })));
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");
        static Task<HttpResponseMessage> TagAsync(HttpClient who, string kind, Guid id, params string[] add) => who.PostAsync("/api/assistant/tags", Body(new { record = new { kind, id }, add }));

        var unknown = await TagAsync(claude, "lead", lead, "VIP", "Very important");
        await unknown.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "unknown_choice");
        (await unknown.Content.ReadAsStringAsync()).Should().Contain("Very important").And.Contain("Choose one of: VIP.");
        await (await TagAsync(claude, "task", lead, "VIP")).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "unknown_choice");
        await (await TagAsync(claude, "lead", lead)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await TagAsync(claude, "deal", secret, "VIP")).ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found");
        await (await TagAsync(claude, "lead", Guid.NewGuid(), "VIP")).ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found");
        (await TagAsync(claude, "member", member, "VIP")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "a sales rep does not change members");
        (await TagAsync(team.Reader, "lead", lead, "VIP")).StatusCode.Should().Be(HttpStatusCode.Forbidden, "somebody who may only read changes nothing");
        (await team.App.Services.Read(db => db.RecordTags.Count())).Should().Be(0);

        (await TagAsync(await team.App.ClaudeAsync(team.Owner, team.Org, "change"), "member", member, "VIP")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── many leads at once ───────────────────────────────────────────────────

    private static Task<HttpResponseMessage> HandOverAsync(HttpClient who, params (Guid? To, Guid[] Ids)[] groups) =>
        who.PostAsync("/api/assistant/leads/owners", Body(new { groups = groups.Select(g => new { to = g.To, ids = g.Ids }) }));

    private static Task<List<string>> OwnersAsync(ClubTeam team) => team.App.Services.Read(db => db.Leads.OrderBy(l => l.Name)
        .Select(l => l.Name + ": " + (l.AssignedToUserId == null ? "nobody" : db.Users.Single(u => u.Id == l.AssignedToUserId).Name)).ToList());

    private static async Task ManyLeadsAreHandedOver(ClubTeam team)
    {
        var (anna, beat, carla, dora) = (await LeadAsync(team, "Anna"), await LeadAsync(team, "Beat"), await LeadAsync(team, "Carla"), await LeadAsync(team, "Dora"));
        await team.App.ChangeAsync(db =>
        {
            db.Leads.Single(l => l.Id == anna).AssignedToUserId = null;
            db.Leads.Single(l => l.Id == beat).AssignedToUserId = team.OwnerId;
            db.Leads.Single(l => l.Id == dora).IsConverted = true;
        });
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        var gone = Guid.NewGuid();
        var answer = await SaidAsync(HandOverAsync(claude, (team.OwnerId, [anna, beat, dora, gone]), (team.RepId, [carla])));

        (answer.GetProperty("changed").GetInt32(), answer.GetProperty("left").EnumerateArray().Select(id => id.GetGuid()).ToList()).Should().BeEquivalentTo((1, new[] { dora, gone }), "the others were theirs already");
        (await OwnersAsync(team)).Should().Equal("Anna: Olga Owner", "Beat: Olga Owner", "Carla: René Rep", "Dora: René Rep");
        (await HistoryAsync(team, anna)).Should().Contain("René Rep (Claude): Assigned to Olga Owner");
        (await team.App.Services.Read(db => db.Notifications.Where(n => n.UserId == team.OwnerId).Select(n => n.Title).ToList())).Should().ContainSingle("one line for all of them").Which.Should().Contain("assigned you");

        // What it says of before gives them back, also to nobody.
        var before = answer.GetProperty("before").EnumerateArray().Select(g => (To: g.GetProperty("to") is { ValueKind: JsonValueKind.String } to ? to.GetGuid() : (Guid?)null, Ids: g.GetProperty("ids").EnumerateArray().Select(id => id.GetGuid()).ToArray())).ToArray();
        (await SaidAsync(HandOverAsync(claude, before))).GetProperty("changed").GetInt32().Should().Be(1);
        (await SaidAsync(HandOverAsync(claude, (null, [dora])))).GetProperty("changed").GetInt32().Should().Be(0, "a customer keeps who had them");
        (await OwnersAsync(team)).Should().Equal("Anna: nobody", "Beat: Olga Owner", "Carla: René Rep", "Dora: René Rep");
    }

    [Fact]
    public async Task ManyLeadsAreHandedOverAtOnce_AndTheAnswerGivesThemBack()
    {
        await using var team = await OpenAsync();
        await ManyLeadsAreHandedOver(team);
    }

    [SqlServerFact]
    public Task ManyLeadsAreHandedOver_OnSqlServer() => OnSqlServerAsync(ManyLeadsAreHandedOver);

    [Fact]
    public async Task ManyLeadsGoOnlyToColleagues_EachToOne_AndNotMoreThanTwoHundred()
    {
        await using var team = await OpenAsync();
        var lead = await LeadAsync(team, "Anna");
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org, "change");

        await (await HandOverAsync(claude, (team.OwnerId, [lead]), (Guid.NewGuid(), [Guid.NewGuid()]))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await HandOverAsync(claude, (team.OwnerId, [lead]), (team.RepId, [lead]))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await HandOverAsync(claude, (team.OwnerId, Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToArray()))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await HandOverAsync(claude)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await claude.PostAsync("/api/assistant/leads/owners", Body(new { groups = new object?[] { null } }))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        // Forgetting to say to whom is not the same as saying to nobody.
        (await claude.PostAsync("/api/assistant/leads/owners", Body(new { groups = new[] { new { ids = new[] { lead } } } }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await HandOverAsync(await team.App.ClaudeAsync(team.Reader, team.Org, "change"), (team.OwnerId, [lead]))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await HandOverAsync(await team.App.ClaudeAsync(team.Rep, team.Org), (team.OwnerId, [lead]))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "it is only to look things up");

        (await OwnersAsync(team)).Should().Equal("Anna: René Rep");
    }

    // ── who may ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhoMayOnlyReadChangesNothingThroughClaudeEither()
    {
        await using var team = await OpenAsync();
        var lead = await LeadAsync(team, "Ueli Örtli");
        var claude = await team.App.ClaudeAsync(team.Reader, team.Org, "change");

        foreach (var (method, path, body) in new (HttpMethod, string, object)[]
        {
            (HttpMethod.Put, $"/api/leads/{lead}", new { phone = "1" }), (HttpMethod.Put, $"/api/leads/{lead}/assign", new { assignedToUserId = team.RepId }),
            (HttpMethod.Post, "/api/deals", new { name = "A deal" }), (HttpMethod.Post, "/api/contacts", new { name = "Anna", email = "anna@example.com" }),
            (HttpMethod.Post, "/api/companies", new { name = "Alpine Tours" }), (HttpMethod.Post, $"/api/leads/meetings/{Guid.NewGuid()}/approve", new { }),
        })
            (await claude.SendAsync(new HttpRequestMessage(method, path) { Content = Body(body) })).StatusCode.Should().Be(HttpStatusCode.Forbidden, path);
    }

    // ── what the tests share ─────────────────────────────────────────────────

    /// <summary>The answer, which never holds what is closed to Claude.</summary>
    private static async Task<JsonElement> SaidAsync(Task<HttpResponseMessage> asked)
    {
        using var said = await ClaudeDoor.JsonAsync(await asked);
        said.RootElement.GetRawText().Should().NotContain("SECRET");
        return said.RootElement.Clone();
    }

    private static async Task<Guid> LeadAsync(ClubTeam team, string name, string? tracker = null, string status = "New")
    {
        var id = Guid.NewGuid();
        await team.App.ChangeAsync(db => db.Leads.Add(new Lead
        {
            Id = id, OrganizationId = team.Org, UserId = team.OwnerId, AssignedToUserId = team.RepId, Name = name, Email = "ueli@example.com", Status = status, PipelineState = tracker, CreatedAtUtc = DateTime.UtcNow,
        }));
        return id;
    }

    /// <summary>What the history says of this record since Claude has been at it.</summary>
    private static Task<List<string>> HistoryAsync(ClubTeam team, Guid record) => team.App.Services.Read(db =>
        db.AuditEvents.Where(e => e.EntityId == record && e.Action != "created").OrderBy(e => e.CreatedAtUtc).Select(e => $"{e.ActorName}: {e.Summary}").ToList());
}
