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
        Groups(await AnswerAsync(await AskAsync(owner, "reasons", Question("owner")))).Select(g => g[..g.IndexOf(',')]).Should().Equal("Nobody 4", "owner@example.com 2");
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
        await LoseAsync("They bought a boat", 50, "EUR", category: "Competitor");
        await LoseAsync(null, null);
        await LoseAsync("A secret", 99999, isPrivate: true);

        var answer = await AnswerAsync(await AskAsync(rep, "reasons", new { of = "deals", from = Named(0), groupBy = "step" }));

        (answer.GetProperty("total").GetInt32(), answer.GetProperty("withoutReason").GetInt32(), answer.GetProperty("withoutAmount").GetInt32()).Should().Be((4, 1, 1));
        Reasons(answer).Select(r => r.ToLowerInvariant()).Should().Equal("too expensive 2", "competitor 1");
        Items(answer)[1].GetProperty("said")[0].GetString().Should().Be("They bought a boat");
        answer.GetProperty("sum").EnumerateObject().Select(s => (s.Name, s.Value.GetDecimal())).Should().Equal(("CHF", 3000.30m), ("EUR", 50m));
        Groups(answer).Select(g => g[..g.IndexOf(':')]).Should().Equal("Qualified 3, 1 without", "Proposal 1, 0 without");
        (await AnswerAsync(await AskAsync(owner, "reasons", new { of = "deals", from = Named(0) }))).GetProperty("total").GetInt32().Should().Be(5, "the owner sees every deal");
    }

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
