using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What a deleted deal leaves behind: its tasks, what was written down about it, its contracts and
/// its history. Of an open deal the team goes on seeing them. Of a private one they stay with
/// whoever made them, whom they are given to, and who may see every deal, in the app as for Claude.
/// </summary>
public class DeletedDealsTests
{
    private const string Deal = "Membership of the founder",
        Given = "Offer for the founder", Loose = "References of the founder", Done = "Flowers for the founder",
        Call = "Call with the founder", Note = "Note about the founder", Paper = "Contract of the founder";
    private static readonly string[] Work = [Given, Loose, Call, Note, Paper];
    private static readonly string[] Lines = [Deal, Given, Loose, Done];

    /// <summary>A deal of the rep's that is given to a colleague, with work on it, and somebody else in sales.</summary>
    private sealed record Sale(ClubTeam Team, HttpClient Colleague, HttpClient Other, Guid Lead, Guid Id);

    private static async Task<Sale> SellAsync(ClubTeam team, bool isPrivate)
    {
        var (colleague, colleagueId) = await SignInAsync(team.App, "colleague@example.com");
        var (other, otherId) = await SignInAsync(team.App, "other@example.com");
        foreach (var id in new[] { colleagueId, otherId }) await AddMemberAsync(team.App, team.Org, id, OrgMemberRole.Member);

        var lead = await MakeAsync(team.Rep, "leads", new { name = "Anna Muster", email = "anna@example.com", status = "New" });
        var deal = (await Json(await team.Rep.PostAsync($"/api/leads/{lead}/convert", Body(new { createDeal = true, dealName = Deal, dealAmount = 50000 })))).GetProperty("dealId").GetGuid();
        await Json(await team.Rep.PutAsync($"/api/deals/{deal}", Body(new { isPrivate, assigneeId = colleagueId })));

        await MakeAsync(team.Rep, "tasks", new { title = Given, dealId = deal, assigneeId = colleagueId });
        await MakeAsync(team.Rep, "tasks", new { title = Loose, dealId = deal });
        await MakeAsync(team.Rep, "activities", new { type = "call", subject = Call, dealId = deal, leadId = lead });
        await MakeAsync(team.Rep, "activities", new { type = "note", subject = Note, dealId = deal });
        await Json(await team.Rep.PutAsync($"/api/contracts/{await MakeAsync(team.Rep, "contracts/draft", new { dealId = deal })}", Body(new { title = Paper })));
        // One that is gone before the deal is.
        var done = await MakeAsync(team.Rep, "tasks", new { title = Done, dealId = deal });
        (await team.Owner.DeleteAsync($"/api/tasks/{done}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        return new Sale(team, colleague.In(team.Org), other.In(team.Org), lead, deal);
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue($"{res.RequestMessage?.Method} {res.RequestMessage?.RequestUri} answered {(int)res.StatusCode}: {body.Replace("{", "(").Replace("}", ")")}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<Guid> MakeAsync(HttpClient who, string what, object with) =>
        (await Json(await who.PostAsync($"/api/{what}", Body(with)))).GetProperty("id").GetGuid();

    private static Task DeleteAsync(Sale sale) => DeleteAsync(sale.Team, sale.Id);

    private static async Task DeleteAsync(ClubTeam team, Guid deal)
    {
        var answer = await team.Owner.DeleteAsync($"/api/deals/{deal}");
        answer.StatusCode.Should().Be(HttpStatusCode.NoContent, (await answer.Content.ReadAsStringAsync()).Replace("{", "(").Replace("}", ")"));
    }

    /// <summary>Which of these stand in the answers this person gets.</summary>
    private static async Task<string[]> OfAsync(string[] words, params Task<string>[] answers)
    {
        var all = string.Join("\n", await Task.WhenAll(answers));
        return Array.FindAll(words, all.Contains);
    }

    private static async Task<string> LookAsync(HttpClient who, string what, object question) => (await ClubTeam.LookAsync(who, what, question)).GetRawText();

    /// <summary>What of the work this person finds, in the lists of the app and in what Claude looks up for them.</summary>
    private static async Task<(string[] App, string[] Claude)> WorkOfAsync(HttpClient who, Guid lead) => (
        await OfAsync(Work, new[] { "tasks?pageSize=100", "tasks/all", "activities?pageSize=100", "activities/all", $"activities/lead/{lead}", "search?q=founder", $"contracts/for-lead/{lead}" }
            .Select(list => who.GetStringAsync($"/api/{list}")).ToArray()),
        await OfAsync(Work, LookAsync(who, "work", new { what = "tasks", take = 50 }), LookAsync(who, "activity", new { take = 50 }), LookAsync(who, "search", new { words = new[] { "founder" }, take = 50 }),
            who.GetStringAsync($"/api/assistant/look/record/lead/{lead}")));

    private static async Task ShouldReadAsync(HttpClient who, string name, params string[] lines)
    {
        (await OfAsync(Lines, who.GetStringAsync("/api/audit?limit=500"))).Should().BeEquivalentTo(lines, "that is the history {0} sees in the app", name);
        (await OfAsync(Lines, LookAsync(who, "changes", new { take = 100 }))).Should().BeEquivalentTo(lines, "that is the history Claude finds for {0}", name);
    }

    private static async Task ShouldSeeAsync(HttpClient who, string name, Guid lead, string[] work, string[] lines)
    {
        var (app, claude) = await WorkOfAsync(who, lead);
        app.Should().BeEquivalentTo(work, "that is the work {0} sees in the app", name);
        claude.Should().BeEquivalentTo(work, "that is the work Claude finds for {0}", name);
        await ShouldReadAsync(who, name, lines);
    }

    private static async Task WhoSeesWhatAsync(ClubTeam team, bool isPrivate)
    {
        var sale = await SellAsync(team, isPrivate);
        await ShouldSeeAsync(team.Owner, "the owner", sale.Lead, Work, Lines);
        await ShouldSeeAsync(team.Rep, "its maker", sale.Lead, Work, Lines);
        await ShouldSeeAsync(sale.Colleague, "whom it is given to", sale.Lead, Work, isPrivate ? [Deal, Given, Loose] : Lines);
        await ShouldSeeAsync(sale.Other, "somebody else", sale.Lead, isPrivate ? [] : Work, isPrivate ? [] : Lines);

        await DeleteAsync(sale);

        var lead = await Json(await team.Owner.GetAsync($"/api/leads/{sale.Lead}"));
        lead.GetProperty("isConverted").GetBoolean().Should().BeTrue();
        lead.GetProperty("convertedToDealId").ValueKind.Should().Be(JsonValueKind.Null, "the lead it came from stays converted, to its contact alone");
        // The note was on nothing but the deal: on no record any more, it stays with whoever wrote it.
        string[] everybodys = [Given, Loose, Call, Paper];
        await ShouldSeeAsync(team.Owner, "the owner afterwards", sale.Lead, Work, Lines);
        await ShouldSeeAsync(team.Rep, "their maker afterwards", sale.Lead, Work, Lines);
        await ShouldSeeAsync(sale.Colleague, "whom one is given to afterwards", sale.Lead, isPrivate ? [Given] : everybodys, isPrivate ? [Given] : Lines);
        await ShouldSeeAsync(sale.Other, "somebody else afterwards", sale.Lead, isPrivate ? [] : everybodys, isPrivate ? [] : Lines);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ItsWorkAndItsHistoryStayAsVisibleAsTheyWere(bool isPrivate)
    {
        await using var team = await ClubTeam.OpenAsync();
        await WhoSeesWhatAsync(team, isPrivate);
    }

    [SqlServerFact]
    public Task OfAPrivateDealTheyStayAsHiddenAsTheyWere_OnSqlServer() => ClubTeam.OnSqlServerAsync(team => WhoSeesWhatAsync(team, isPrivate: true));

    [SqlServerFact]
    public Task OfAnOpenDealTheTeamGoesOnSeeingThem_OnSqlServer() => ClubTeam.OnSqlServerAsync(team => WhoSeesWhatAsync(team, isPrivate: false));

    [Fact]
    public async Task ARepeatingTaskGoesOnWithWhomItWas()
    {
        await using var team = await ClubTeam.OpenAsync();
        var deal = await MakeAsync(team.Rep, "deals", new { name = Deal, value = "50000" });
        await Json(await team.Rep.PutAsync($"/api/deals/{deal}", Body(new { isPrivate = true })));
        var weekly = await MakeAsync(team.Rep, "tasks", new { title = Loose, dealId = deal, dueDateUtc = DateTime.UtcNow.AddDays(1), recurrence = "weekly" });
        await DeleteAsync(team, deal);

        await Json(await team.Rep.PatchAsync($"/api/tasks/{weekly}/status", Body(new { status = "completed" })));

        (await Json(await team.Rep.GetAsync("/api/tasks/all"))).EnumerateArray().Select(t => t.GetProperty("title").GetString()).Should().Equal(Loose, Loose);
        (await Json(await team.Reader.GetAsync("/api/tasks/all"))).GetArrayLength().Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HowItStoodWhenItWasDeletedDecidesWhoReadsItsHistory(bool privateInTheEnd)
    {
        await using var team = await ClubTeam.OpenAsync();
        var deal = await MakeAsync(team.Rep, "deals", new { name = Deal, value = "50000" });
        await Json(await team.Rep.PutAsync($"/api/deals/{deal}", Body(new { isPrivate = !privateInTheEnd })));
        await Json(await team.Rep.PutAsync($"/api/deals/{deal}", Body(new { description = "Met the board" })));
        await Json(await team.Rep.PutAsync($"/api/deals/{deal}", Body(new { isPrivate = privateInTheEnd })));

        await DeleteAsync(team, deal);

        await ShouldReadAsync(team.Rep, "its maker", Deal);
        await ShouldReadAsync(team.Reader, "somebody else", privateInTheEnd ? [] : [Deal]);
    }

    [Fact]
    public async Task WhereNothingSaysHowItStood_ItsHistoryStaysWithWhoseItWas()
    {
        // Lines from before it was kept, of records that are gone.
        await using var team = await ClubTeam.OpenAsync();
        await team.App.ChangeAsync(db => db.AuditEvents.AddRange(new[] { ("deal", Deal), ("task", Given) }.Select(r => new AuditEvent
        {
            Id = Guid.NewGuid(), OrganizationId = team.Org, OwnerUserId = team.RepId, EntityType = r.Item1, EntityId = Guid.NewGuid(), EntityLabel = r.Item2,
            Action = "deleted", Summary = "Deleted", ActorName = "Olga Owner", CreatedAtUtc = DateTime.UtcNow,
        })));

        await ShouldReadAsync(team.Owner, "the owner", Deal, Given);
        await ShouldReadAsync(team.Rep, "their maker", Deal, Given);
        await ShouldReadAsync(team.Reader, "somebody else");
    }
}
