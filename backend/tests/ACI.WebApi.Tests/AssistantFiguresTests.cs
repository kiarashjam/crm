using System.Net;
using System.Text.Json;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.LookWorld;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What Claude adds up about a past period: the recap email's figures, for those who may receive it, and why
/// leads and deals were lost, counted by hand here.
/// </summary>
public class AssistantFiguresTests
{
    private static Task<HttpResponseMessage> AskAsync(HttpClient person, string about, object question) => person.PostAsync($"/api/assistant/look/{about}", Body(question));

    /// <summary>One line a reason: "No Response 2", or "Profile (us) 1" for one of the workspace's own.</summary>
    private static List<string> Reasons(JsonElement answer) => Items(answer).Select(i =>
        $"{i.GetProperty("reason").GetString()}{(i.GetProperty("byUs").GetBoolean() ? " (us)" : "")} {i.GetProperty("count")}").ToList();

    private static List<string> Groups(JsonElement answer) => answer.GetProperty("groups").EnumerateArray().Select(g =>
        $"{g.GetProperty("key").GetString()} {g.GetProperty("count")}, {g.GetProperty("withoutReason")} without: {string.Join(", ", Reasons(g))}").ToList();

    // ── the recap ────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheRecapIsOfThePeriodAsked_BesideTheOneBefore()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var monday = Day(-(((int)TimeZoneInfo.ConvertTimeFromUtc(Now, Zurich).DayOfWeek + 6) % 7));
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            // Two weeks ago one, last week three, this week one; and a deal won on last week's Sunday evening.
            foreach (var at in new[] { monday.AddDays(-9), monday.AddDays(-7).AddHours(1), monday.AddDays(-4), monday.AddHours(-1), monday.AddMinutes(1) })
                db.Leads.Add(new Lead { Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = "Nora", Status = "New", Source = "Website", CreatedAtUtc = at });
            db.Deals.Add(new Deal
            {
                Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = "Villa", Value = "900", Amount = 900, Currency = "CHF", IsWon = true,
                CreatedAtUtc = monday.AddDays(-20), ClosedAtUtc = monday.AddHours(-2),
            });
        });
        var lastWeek = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(monday, Zurich)).AddDays(-7);

        var asked = await AnswerAsync(await AskAsync(owner, "recap", new { every = "week", from = lastWeek.AddDays(3).ToString("yyyy-MM-dd") }));
        var running = await AnswerAsync(await AskAsync(owner, "recap", new { every = "week", from = Named(0) }));
        var month = await AnswerAsync(await AskAsync(owner, "recap", new { every = "month" }));

        (asked.GetProperty("from").GetString(), asked.GetProperty("to").GetString(), asked.GetProperty("beforeFrom").GetString())
            .Should().Be((lastWeek.ToString("yyyy-MM-dd"), lastWeek.AddDays(6).ToString("yyyy-MM-dd"), lastWeek.AddDays(-7).ToString("yyyy-MM-dd")));
        var sales = asked.GetProperty("sales");
        (sales.GetProperty("newLeads").GetProperty("now").GetInt32(), sales.GetProperty("newLeads").GetProperty("before").GetInt32()).Should().Be((3, 1));
        sales.GetProperty("wonValue")[0].GetProperty("now").GetDecimal().Should().Be(900);
        asked.GetProperty("openLeads").EnumerateArray().Select(s => $"{s.GetProperty("key")} {s.GetProperty("count")}")
            .Should().Equal("Outreach 5", "Meeting 0", "Contract 0", "Signature 0", "Deposit 0");
        (asked.GetProperty("stillRunning").GetBoolean(), running.GetProperty("stillRunning").GetBoolean()).Should().Be((false, true));
        running.GetProperty("sales").GetProperty("newLeads").GetProperty("now").GetInt32().Should().Be(1);
        string.CompareOrdinal(month.GetProperty("to").GetString(), Named(0)).Should().BeNegative("left out, it is the period that has ended");
        await (await AskAsync(owner, "recap", new { every = "week", from = Named(1) })).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await AskAsync(owner, "recap", new { every = "year" })).ShouldSayAsync(HttpStatusCode.BadRequest, "There is: Day, Week, Month.");
    }

    [Fact]
    public async Task TheRecapIsForThoseWhoMayReceiveItsEmail()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        foreach (var preset in MemberPermissions.Presets.Select(p => p.Key).Where(p => p != "owner"))
        {
            var colleague = await ColleagueAsync(app, owner, club, preset);
            var mayReceive = (await AnswerAsync(await colleague.GetAsync("/api/settings/recaps"))).GetProperty("eligible").GetBoolean();
            (await AskAsync(colleague, "recap", new { every = "day" })).StatusCode.Should().Be(mayReceive ? HttpStatusCode.OK : HttpStatusCode.Forbidden, preset);
        }
    }

    // ── why leads were lost ──────────────────────────────────────────────────

    [Fact]
    public async Task LostLeadsAreCountedByWhatWasRecorded_ByCustomersAndByUsApart_AndThoseWithoutAReasonToo()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            void Lead(string status, string? tracker, int daysAgo, Guid? owner = null, bool converted = false)
            {
                var lead = new Lead
                {
                    Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = "Nora", Status = status, PipelineState = tracker, AssignedToUserId = owner, IsConverted = converted,
                    CreatedAtUtc = Now.AddDays(-200),
                };
                db.Leads.Add(lead);
                db.LeadStatusEvents.Add(new LeadStatusEvent { Id = Guid.NewGuid(), OrganizationId = club, LeadId = lead.Id, FromStatus = "New", ToStatus = status, ChangedAtUtc = Now.AddDays(-daysAgo) });
            }
            const string outreach = "\"outreachStatus\": \"contacted\", \"contactOutcome\": \"not_interested\"", meeting = "\"meetingAttended\": true, \"stillInterested\": false";
            Lead("Lost", $$"""{ {{outreach}}, "dropoutReason": "no_response" }""", 3, ownerId);
            Lead("Lost", $$"""{ {{meeting}}, "dropoutReason": "no_response" }""", 4);
            // Explained at outreach, and the meeting filled in since: the report counts it at outreach.
            Lead("Lost", $$"""{ {{meeting}}, "dropoutReason": "has_kids", "dropoutReasonPhase": 1 }""", 5);
            Lead("Lost", $$"""{ {{meeting}}, "dropoutReason": "other", "dropoutReasonOther": "Moved to a boat" }""", 6);
            Lead("Lost", null, 7, ownerId);
            Lead("Lost", """{ "contractStatus": "profile_rejected", "rejectionReason": "other", "rejectionReasonOther": "Rude to the desk" }""", 8);
            // Not in the count: lost long ago, not lost, a customer.
            Lead("Lost", $$"""{ {{outreach}}, "dropoutReason": "no_response" }""", 90);
            Lead("New", null, 1);
            Lead("Lost", null, 1, converted: true);
        });
        object Question(string? groupBy = null) => new { of = "leads", from = Named(-30), to = Named(0), groupBy };

        var answer = await AnswerAsync(await AskAsync(owner, "reasons", Question()));

        (answer.GetProperty("total").GetInt32(), answer.GetProperty("withoutReason").GetInt32()).Should().Be((6, 1));
        Reasons(answer).Should().Equal("No Response 2", "Children Not Permitted 1", "Other (us) 1", "Other Reason 1");
        Items(answer).SelectMany(i => i.GetProperty("said").EnumerateArray().Select(s => s.GetString())).Should().BeEquivalentTo("Moved to a boat", "Rude to the desk");
        Groups(await AnswerAsync(await AskAsync(owner, "reasons", Question("step")))).Should().Equal(
            "Meeting 2, 0 without: No Response 1, Other Reason 1", "Outreach 2, 0 without: Children Not Permitted 1, No Response 1",
            "Contract 1, 0 without: Other (us) 1", "Not recorded 1, 1 without: ");
        Groups(await AnswerAsync(await AskAsync(owner, "reasons", Question("owner")))).Select(g => g[..g.IndexOf(',')])
            .Should().Equal(["owner@example.com 6"], "those given to nobody count for whoever made them, as with deals");
    }

    [Fact]
    public async Task ThePeriodAndItsMonthsAreTheClubs()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        // Half past eleven on New Year's Eve in London is the new year in Zurich.
        await app.ChangeAsync(db => db.Leads.Add(new Lead
        {
            Id = Guid.NewGuid(), OrganizationId = club, UserId = db.Organizations.Single(o => o.Id == club).OwnerUserId, Name = "Nora", Status = "Lost", CreatedAtUtc = new DateTime(2025, 12, 31, 23, 30, 0, DateTimeKind.Utc),
        }));
        async Task<List<string>> LostAsync(string from, string to) => Groups(await AnswerAsync(await AskAsync(owner, "reasons", new { of = "leads", from, to, groupBy = "month" })));

        (await LostAsync("2026-01-01", "2026-01-01")).Should().Equal("2026-01 1, 1 without: ");
        (await LostAsync("2025-12-01", "2025-12-31")).Should().BeEmpty("it was lost after that");
    }

    // ── why deals were lost ──────────────────────────────────────────────────

    [Fact]
    public async Task LostDealsAreThoseThePersonSees_WithWhatTheyWereWorth_AtTheStepTheyWereLostFrom()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var rep = await ColleagueAsync(app, owner, club, "sales_rep");
        var pipeline = await IdAsync(owner.PostAsync("/api/pipelines", Body(new { name = "Memberships" })));
        Task<Guid> StageAsync(string name, int order, bool isLost = false) => IdAsync(owner.PostAsync("/api/dealstages", Body(new { pipelineId = pipeline, name, displayOrder = order, isLost })));
        var (first, second, lost) = (await StageAsync("Qualified", 1), await StageAsync("Proposal", 2), await StageAsync("Gone", 3, isLost: true));
        async Task LoseAsync(string? why, decimal? amount, string currency = "CHF", string? category = null, bool isPrivate = false, Guid? from = null)
        {
            var deal = await IdAsync(owner.PostAsync("/api/deals", Body(new { name = "Villa", amount = amount ?? 1, currency, pipelineId = pipeline, dealStageId = from ?? first })));
            await AnswerAsync(await owner.PutAsync($"/api/deals/{deal}", Body(new { dealStageId = lost, closedReason = why, closedReasonCategory = category, isPrivate })));
            if (amount == null) await app.ChangeAsync(db => db.Deals.Single(d => d.Id == deal).Value = "to be agreed");
        }
        await LoseAsync("Too expensive", 1000.10m);
        await LoseAsync("too expensive ", 2000.20m, from: second);
        await LoseAsync("They bought a boat", 50.25m, "EUR", category: "Competitor");
        await LoseAsync(null, null);
        await LoseAsync("A secret", 99999, isPrivate: true);

        var answer = await AnswerAsync(await AskAsync(rep, "reasons", new { of = "deals", from = Named(0), groupBy = "step" }));

        (answer.GetProperty("total").GetInt32(), answer.GetProperty("withoutReason").GetInt32(), answer.GetProperty("withoutAmount").GetInt32()).Should().Be((4, 1, 1));
        Reasons(answer).Select(r => r.ToLowerInvariant()).Should().Equal("too expensive 2", "competitor 1");
        Items(answer)[1].GetProperty("said")[0].GetString().Should().Be("They bought a boat");
        Items(answer).Select(i => i.GetProperty("sum").GetRawText()).Should().Equal("""{"CHF":3000.30}""", """{"EUR":50.25}""");
        answer.GetProperty("withoutReasonSum").ValueKind.Should().Be(JsonValueKind.Null, "nobody knows what it was worth");
        answer.GetProperty("groups")[1].GetProperty("sum").GetRawText().Should().Be("""{"CHF":2000.20}""");
        answer.GetProperty("sum").EnumerateObject().Select(s => (s.Name, s.Value.GetDecimal())).Should().Equal(("CHF", 3000.30m), ("EUR", 50.25m));
        Groups(answer).Select(g => g[..g.IndexOf(':')]).Should().Equal("Qualified 3, 1 without", "Proposal 1, 0 without");
        (await AnswerAsync(await AskAsync(owner, "reasons", new { of = "deals", from = Named(0) }))).GetProperty("total").GetInt32().Should().Be(5, "the owner sees every deal");
    }

    // ── what one colleague did ───────────────────────────────────────────────

    private static async Task<JsonElement> DidAsync(HttpClient person, Guid? who, string from, string? to = null)
    {
        var answer = await AnswerAsync(await AskAsync(person, "colleague", new { who, from, to }));
        // The newest first, each time.
        foreach (var item in Items(answer)) item.GetProperty("latest").EnumerateArray().Select(r => r.GetProperty("when").GetDateTime()).Should().BeInDescendingOrder();
        return answer;
    }

    /// <summary>One line a sort: "deals_won 1 {"CHF":900}: Villa (CHF 900)".</summary>
    private static List<string> Did(JsonElement answer) => Items(answer).Select(i =>
        $"{i.GetProperty("what")} {i.GetProperty("count")}{(i.GetProperty("sum") is { ValueKind: JsonValueKind.Object } sum ? $" {sum.GetRawText()}" : "")}: "
        + string.Join("; ", i.GetProperty("latest").EnumerateArray().Select(r => $"{r.GetProperty("title")}{(r.GetProperty("detail").GetString() is { } detail ? $" ({detail})" : "")}"))).ToList();

    private static async Task WhatAColleagueDid(ClubTeam team)
    {
        var (nora, otto, pia) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await team.App.ChangeAsync(db =>
        {
            foreach (var (id, name) in new[] { (nora, "Nora Novak"), (otto, "Otto Oberli"), (pia, "Pia Pfister") })
                db.Leads.Add(new Lead { Id = id, OrganizationId = team.Org, UserId = team.OwnerId, Name = name, Status = "New", Source = "Website", CreatedAtUtc = Day(-30) });
            void Moved(Guid lead, string from, string to, double at, Guid by) =>
                db.LeadStatusEvents.Add(new LeadStatusEvent { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead, FromStatus = from, ToStatus = to, ChangedByUserId = by, ChangedAtUtc = Day(-3, at) });
            Moved(nora, "New", "Contacted", 9, team.RepId);
            Moved(nora, "Contacted", "Connected", 10, team.RepId);
            Moved(otto, "Contacted", "Lost / Not Interested", 11, team.RepId);
            Moved(pia, "New", "Contacted", 12, team.OwnerId);
            db.AuditEvents.Add(new AuditEvent { Id = Guid.NewGuid(), OrganizationId = team.Org, OwnerUserId = team.RepId, EntityType = "lead", EntityId = pia, Action = "created", Summary = "Lead created", ActorUserId = team.RepId, CreatedAtUtc = Day(-3, 8) });

            Guid Deal(string name, decimal? amount, Guid maker, Guid? owner = null, bool? won = null, int made = -30, int closed = -3, bool isPrivate = false, string currency = "CHF")
            {
                var deal = new Deal
                {
                    Id = Guid.NewGuid(), OrganizationId = team.Org, UserId = maker, AssigneeId = owner, Name = name, Value = amount?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "", Amount = amount, Currency = currency, IsWon = won,
                    IsPrivate = isPrivate, CreatedAtUtc = Day(made, 8), ClosedAtUtc = won == null ? null : Day(closed, 9),
                };
                db.Deals.Add(deal);
                return deal.Id;
            }
            void Step(Guid deal, string? from, string? to, double at, Guid by) =>
                db.DealStageChanges.Add(new DealStageChange { Id = Guid.NewGuid(), DealId = deal, FromStageName = from, ToStageName = to, ChangedByUserId = by, ChangedAtUtc = Day(-3, at) });
            Step(Deal("Villa", 900.50m, team.OwnerId, team.RepId, won: true), "Offer sent", "Won", 9, team.OwnerId);
            Deal("Made by him", 100.50m, team.RepId, won: true, currency: "EUR");
            Deal("Not his", 5000, team.RepId, team.OwnerId, won: true);
            Deal("Long ago", 5000, team.RepId, won: true, closed: -20);
            Deal("Barn", null, team.RepId, won: false);
            var loft = Deal("Loft", 700.50m, team.OwnerId);
            Step(loft, "Enquiry", "Visit", 9, team.RepId);
            Step(loft, "Visit", "Offer sent", 10, team.RepId);
            Step(Deal("New one", 300.50m, team.RepId, made: -3), null, "Enquiry", 8, team.RepId);
            Step(Deal("Secret", 99999, team.OwnerId, isPrivate: true, made: -3), "Enquiry", "Visit", 9, team.OwnerId);
            Step(Deal("Barge", null, team.OwnerId), "Enquiry", null, 9, team.OwnerId);

            void Entry(string type, string subject, int days, Guid? lead = null, Guid? deal = null, string? direction = null, Guid? by = null) => db.Activities.Add(new Activity
            {
                Id = Guid.NewGuid(), OrganizationId = team.Org, UserId = by ?? team.RepId, Type = type, Subject = subject, Direction = direction, LeadId = lead, DealId = deal, OccurredAtUtc = Day(days, 12), CreatedAtUtc = Day(-3, 12),
            });
            Entry("call", "Rang her", -3, lead: nora);
            Entry("demo", "Showed the club", -3, deal: loft);
            Entry("meeting", "Next week", 7, lead: nora);
            Entry("email", "Our offer", -3, lead: nora);
            Entry("email", "Re: Our offer", -3, lead: nora, direction: "inbound");
            // A rule of the app wrote this one, in his name.
            var automatic = new Activity { Id = Guid.NewGuid(), OrganizationId = team.Org, UserId = team.RepId, Type = "email", Subject = "Welcome", LeadId = nora, OccurredAtUtc = Day(-3, 12), CreatedAtUtc = Day(-3, 12) };
            db.Activities.Add(automatic);
            db.OutboundMessages.Add(new OutboundMessage { Id = Guid.NewGuid(), OrganizationId = team.Org, ActivityId = automatic.Id, CountsAsResponse = false, To = "nora@example.com", Subject = "Welcome", Body = "Hello", CreatedAtUtc = Day(-3, 12) });
            Entry("note", "Likes the lake", -3, lead: nora);
            Entry("note", "Not his", -3, lead: nora, by: team.OwnerId);
            Entry("system", "The app's own", -3, lead: nora);
            db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), OrganizationId = team.Org, UserId = team.OwnerId, AssigneeId = team.RepId, Title = "Order wine", Status = Domain.Enums.TaskStatus.Completed, Completed = true, CompletedAtUtc = Day(-3, 12), CreatedAtUtc = Day(-9) });
            db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), OrganizationId = team.Org, UserId = team.OwnerId, AssigneeId = team.RepId, Title = "Still open", CreatedAtUtc = Day(-3) });
        });

        var answer = await DidAsync(team.Owner, team.RepId, Named(-3), Named(-2));

        answer.GetProperty("who").GetProperty("name").GetString().Should().Be("René Rep");
        Did(answer).Should().Equal(
            """deals_won 2 {"CHF":900.50,"EUR":100.50}: """ + string.Join("; ", Order(answer, "deals_won")), "deals_lost 1: Barn", """deals_moved 1 {"CHF":700.50}: Loft (from Enquiry to Offer sent, CHF 700.50)""",
            """deals_opened 1 {"CHF":300.50}: New one (CHF 300.50)""", "leads_added 1: Pia Pfister (Website)", "leads_moved 1: Nora Novak (from New to Connected)",
            "leads_lost 1: Otto Oberli (from Contacted to Lost / Not Interested)", "calls 1: Nora Novak (Rang her)", "meetings 1: Loft (Showed the club)", "emails 1: Nora Novak (Our offer)",
            "notes 1: Nora Novak (Likes the lake)", "tasks_finished 1: Order wine");
        Order(answer, "deals_won").Should().BeEquivalentTo("Villa (CHF 900.50)", "Made by him (EUR 100.50)");
        (Into("leads_moved"), Into("deals_moved"), Into("calls")).Should().Be(("Connected 1: Nora Novak", "Offer sent 1: Loft", null));
        Did(await DidAsync(team.Rep, team.OwnerId, Named(-3), Named(-2))).Should().NotContain(d => d.Contains("Secret"), "a private deal is nobody else's business");
        Did(await DidAsync(team.Owner, team.OwnerId, Named(-3), Named(-2))).Should().Contain(d => d.Contains("Secret")).And.Contain(d => d.Contains("Barge (from Enquiry to no stage)"), "a stage without a name is one too");
        Did(await DidAsync(team.Rep, null, Named(0))).Should().BeEmpty("he did nothing today");

        string? Into(string what) => Items(answer).Single(i => i.GetProperty("what").GetString() == what).GetProperty("into") is { ValueKind: JsonValueKind.Array } into
            ? string.Join("; ", into.EnumerateArray().Select(to => $"{to.GetProperty("key")} {to.GetProperty("count")}: {string.Join(", ", to.GetProperty("names").EnumerateArray())}")) : null;
        static List<string> Order(JsonElement answer, string what) => Items(answer).Single(i => i.GetProperty("what").GetString() == what).GetProperty("latest").EnumerateArray()
            .Select(r => $"{r.GetProperty("title")} ({r.GetProperty("detail")})").ToList();
    }

    [Fact]
    public async Task WhatAColleagueDidIsTheirDealsThatWereClosed_AndWhateverElseTheyDidThemselves()
    {
        await using var team = await ClubTeam.OpenAsync();
        await WhatAColleagueDid(team);

        (await ClubTeam.RefusedAsync(team.Rep, "colleague", new { who = Guid.NewGuid(), from = Named(0) })).Should().Contain("Olga Owner, René Rep, Rita Reader");
        (await ClubTeam.RefusedAsync(team.Rep, "colleague", new { }, "invalid")).Should().Contain("Say \"from\"");
        await team.App.ChangeAsync(db => db.Organizations.Single(o => o.Id == team.Org).SalesModuleOff = true);
        Did(await DidAsync(team.Owner, team.RepId, Named(-3))).Should().Equal("calls 1: Call (Rang her)", "meetings 1: Meeting (Showed the club)", "emails 1: Email (Our offer)", "notes 1: Note (Likes the lake)", "tasks_finished 1: Order wine");
    }

    [SqlServerFact]
    public Task WhatAColleagueDid_OnSqlServer() => ClubTeam.OnSqlServerAsync(WhatAColleagueDid);

    [Theory]
    [InlineData("""{ "of": "people", "from": "2026-01-01" }""", "unknown_choice", "There is: Leads, Deals.")]
    [InlineData("""{ "of": "deals", "from": "2026-01-01", "groupBy": "colour" }""", "unknown_choice", "There is: Month, Owner, Step.")]
    [InlineData("""{ "of": "deals" }""", "invalid", "Say \"from\"")]
    [InlineData("""{ "of": "leads", "from": "2026-02-01", "to": "2026-01-01" }""", "invalid", "ends before it starts")]
    public async Task WhatItDoesNotKnowIsRefused(string question, string errorType, string says)
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        StringContent Content() => new(question, System.Text.Encoding.UTF8, "application/json");

        var refused = await owner.PostAsync("/api/assistant/look/reasons", Content());
        await refused.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, errorType);
        await refused.ShouldSayAsync(HttpStatusCode.BadRequest, says);

        await app.ChangeAsync(db => db.Organizations.Single(o => o.Id == club).SalesModuleOff = true);
        (await owner.PostAsync("/api/assistant/look/reasons", Content())).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
