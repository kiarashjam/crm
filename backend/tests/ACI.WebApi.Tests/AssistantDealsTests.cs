using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.ClubTeam;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// The deals as Claude looks through them: what a person is told has to be what their own board
/// shows them, and a question that cannot be answered has to say so.
/// </summary>
public class AssistantDealsTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    /// <summary>
    /// Two pipelines and deals in every state and two currencies: a private one of the owner's, one
    /// from before stages had ids, one whose stage nobody knows any more, one won only by its stage.
    /// </summary>
    private static Task SeedAsync(ClubTeam team) => team.App.ChangeAsync(db =>
    {
        var (memberships, events) = (Pipeline("Memberships", 0), Pipeline("Events", 1));
        var (enquiry, tour, signed, declined) = (Stage(memberships, "Enquiry", 1), Stage(memberships, "Tour", 2), Stage(memberships, "Signed", 3), Stage(memberships, "Declined", 4));
        var (proposal, held) = (Stage(events, "Proposal", 1), Stage(events, "Held", 2));
        (signed.IsWon, held.IsWon, declined.IsLost) = (true, true, true);
        db.Pipelines.AddRange(memberships, events);
        db.DealStages.AddRange(enquiry, tour, signed, declined, proposal, held);
        var bank = new Company { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Berner Kantonalbank", Location = "Köniz", CreatedAtUtc = Now };
        var zoe = new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Zoë Müller", Email = "zoe@example.com", CreatedAtUtc = Now };
        db.AddRange(bank, zoe);

        Deal("Alpine wedding", enquiry, 1000, d => { d.AssigneeId = team.OwnerId; d.ExpectedCloseDateUtc = WorkspaceToday.AddDays(3); });
        Deal("Company year", enquiry, 2000.50m, d => { d.AssigneeId = team.RepId; d.Currency = "eur "; d.CompanyId = bank.Id; d.ExpectedCloseDateUtc = WorkspaceToday.AddDays(-1); });
        Deal("The founder's secret", enquiry, 5000, d => { d.IsPrivate = true; d.Description = "Nobody may know"; });
        Deal("Birthday", tour, 500.25m, d => { d.UserId = team.RepId; d.ContactId = zoe.Id; });
        Deal("From before ids", null, 400, d => d.Stage = " enquiry");
        Deal("From another tool", null, null, d => d.Stage = "Whatever");
        Deal("Summer party", proposal, 999);
        Deal("Family membership", signed, 3000, d => { d.IsWon = true; d.ClosedAtUtc = Now.AddDays(-2); });
        Deal("Won by its stage", signed, 70, d => d.Currency = null);
        Deal("Winter ball", declined, 700, d => { d.IsWon = false; d.ClosedAtUtc = Now.AddDays(-1); d.ClosedReason = "Far too expensive"; });
        Deal("Spring ball", declined, 800, d => { d.IsWon = false; d.ClosedAtUtc = Now.AddDays(-3); d.ClosedReasonCategory = "Timing"; d.ClosedReason = "Not before 2028"; });
        Deal("Autumn ball", declined, 900, d => { d.IsWon = false; d.ClosedAtUtc = Now.AddDays(-4); });

        Pipeline Pipeline(string name, int order) => new() { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = name, DisplayOrder = order };
        DealStage Stage(Pipeline of, string name, int order) => new() { Id = Guid.NewGuid(), PipelineId = of.Id, Name = name, DisplayOrder = order };
        void Deal(string name, DealStage? stage, decimal? amount, Action<Deal>? more = null)
        {
            var deal = new Deal
            {
                Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Amount = amount, Value = "", Currency = "CHF",
                PipelineId = stage?.PipelineId, DealStageId = stage?.Id, Stage = stage?.Name, CreatedAtUtc = Now.AddDays(-10),
            };
            more?.Invoke(deal);
            db.Deals.Add(deal);
        }
    });

    private static IEnumerable<string> Names(JsonElement answer) => answer.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("name").GetString()!);

    private static IEnumerable<string?> Keys(JsonElement answer) => answer.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("key").GetString());

    private static Dictionary<string, decimal> Sum(JsonElement of) => of.GetProperty("sum").EnumerateObject().ToDictionary(s => s.Name, s => s.Value.GetDecimal());

    [Fact]
    public async Task EverybodyIsToldTheSumsOfTheirOwnBoard()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        foreach (var (who, open) in new[] { (team.Owner, 7899.25m), (team.Rep, 2899.25m), (await team.App.ClaudeAsync(team.Rep, team.Org), 2899.25m) })
        {
            var answer = await LookAsync(who, "deals", new { });
            answer.GetProperty("total").GetInt32().Should().Be(open > 5000 ? 7 : 6, "a private deal is its owner's");
            Sum(answer).Should().Equal(new Dictionary<string, decimal> { ["CHF"] = open, ["EUR"] = 2000.50m });
            answer.GetProperty("withoutAmount").GetInt32().Should().Be(1);
        }

        // The board shows one pipeline at a time.
        foreach (var who in new[] { team.Owner, team.Rep })
        {
            var pipelines = (await LookAsync(who, "deals", new { groupBy = "pipeline", state = "all" })).GetProperty("groups").EnumerateArray().ToList();
            pipelines.Should().HaveCount(2);
            foreach (var pipeline in pipelines.Select(p => p.GetProperty("id").GetGuid()))
            {
                using var board = await ClaudeDoor.JsonAsync(await who.GetAsync($"/api/deals/board?pipelineId={pipeline}"));
                foreach (var state in new[] { "open", "won", "lost" })
                {
                    var answer = await LookAsync(who, "deals", new { pipeline, state });
                    var summary = board.RootElement.GetProperty("summary");
                    answer.GetProperty("total").GetInt32().Should().Be(summary.GetProperty(state).GetInt32(), state);
                    if (state != "lost")
                        Sum(answer).Should().Equal(summary.GetProperty($"{state}Totals").EnumerateArray().Where(t => t.GetProperty("count").GetInt32() > t.GetProperty("unreadable").GetInt32())
                            .ToDictionary(t => t.GetProperty("currency").GetString()!, t => t.GetProperty("value").GetDecimal()));
                }
            }
        }
    }

    [Theory]
    [InlineData("stage", "stage", "all", "Enquiry Declined Signed Tour Proposal", "No stage")]
    [InlineData("pipeline", "pipeline", "all", "Memberships Events", null)]
    [InlineData("state", "state", null, "open lost won", null)]
    [InlineData("owner", "owner", "open", "Olga René", null)]
    [InlineData("company", "company", "open", "Berner", "No company")]
    [InlineData("loss_reason", "lossReason", "lost", "Timing Far", "No reason given")]
    public async Task EveryGroupCanBeAskedForAlone(string groupBy, string filter, string? state, string known, string? without)
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        var groups = (await LookAsync(team.Owner, "deals", new { groupBy, state })).GetProperty("groups").EnumerateArray().ToList();

        groups.Select(g => g.GetProperty("key").GetString()!.Split(' ')[0]).Except(["No"]).Should().BeEquivalentTo(known.Split(' '));
        groups.Count(g => g.GetProperty("key").GetString() == without).Should().Be(without == null ? 0 : 1);
        if (groupBy != "stage") groups.Select(g => g.GetProperty("count").GetInt32()).Should().BeInDescendingOrder();
        foreach (var group in groups)
        {
            var question = new Dictionary<string, object?> { ["state"] = state, [filter] = group.GetProperty("id").GetString() ?? group.GetProperty("key").GetString() };
            var alone = await LookAsync(team.Owner, "deals", question);
            alone.GetProperty("total").GetInt32().Should().Be(group.GetProperty("count").GetInt32(), group.GetProperty("key").GetString());
            Sum(alone).Should().Equal(Sum(group), group.GetProperty("key").GetString());
        }
    }

    [Fact]
    public async Task StagesStandInTheOrderOfThePipeline_UnlessTheMostMoneyShouldComeFirst()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        var board = await LookAsync(team.Owner, "deals", new { groupBy = "stage", state = "all" });
        Keys(board).Should().Equal("Enquiry", "Tour", "Signed", "Declined", "Proposal", "No stage");
        board.GetProperty("order").GetString().Should().StartWith("The groups stand in the order of the pipeline.");
        var rich = await LookAsync(team.Owner, "deals", new { groupBy = "stage", sort = "amount" });
        Keys(rich).Should().Equal("Enquiry", "Proposal", "Tour", "No stage");
        rich.GetProperty("order").ValueKind.Should().Be(JsonValueKind.Null);

        // Without a pipeline of its own a workspace has the stages that CadenceE begins with.
        await team.App.ChangeAsync(db =>
        {
            foreach (var deal in db.Deals) (deal.PipelineId, deal.DealStageId, deal.Stage) = (null, null, deal.Stage switch { "Tour" => "Qualification", "Proposal" => "Proposal", "Whatever" => null, _ => "Negotiation" });
            db.Pipelines.RemoveRange(db.Pipelines);
        });
        Keys(await LookAsync(team.Owner, "deals", new { groupBy = "stage", state = "open" })).Should().Equal("Qualification", "Proposal", "Negotiation", "No stage");
    }

    [Fact]
    public async Task AStageThatClosesADealIsNotSaidToBeEmpty()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        Names(await LookAsync(team.Rep, "deals", new { stage = "signed" })).Should().BeEquivalentTo("Family membership", "Won by its stage");
        (await LookAsync(team.Rep, "deals", new { stage = "Tour" })).GetProperty("state").GetString().Should().Be("open");
    }

    [Fact]
    public async Task TwoStagesOfTheSameNameAreToldApart()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        await team.App.ChangeAsync(db => db.DealStages.Single(s => s.Name == "Proposal").Name = "enquiry");

        Keys(await LookAsync(team.Owner, "deals", new { groupBy = "stage" })).Should().BeEquivalentTo("Enquiry (Memberships)", "enquiry (Events)", "Tour", "No stage");
    }

    [Fact]
    public async Task AReasonIsSaidInWords()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        await team.App.ChangeAsync(db => (db.Deals.Single(d => d.Name == "Spring ball").ClosedReasonCategory, db.Deals.Single(d => d.Name == "Autumn ball").ClosedReasonCategory) = ("no_decision", "NoDecision"));

        Keys(await LookAsync(team.Rep, "deals", new { groupBy = "loss_reason" })).Should().BeEquivalentTo("No decision", "Far too expensive");
        Names(await LookAsync(team.Rep, "deals", new { lossReason = "no decision" })).Should().BeEquivalentTo("Spring ball", "Autumn ball");
    }

    [Theory]
    [InlineData("""{"stage":"Hot"}""", "There is no stage \"Hot\". Choose one of: Enquiry, Tour, Signed, Declined, Proposal, Held, No stage.")]
    [InlineData("""{"pipeline":"Menberships"}""", "There is no pipeline \"Menberships\". Choose one of: Memberships, Events.")]
    [InlineData("""{"company":"UBS"}""", "There is no company \"UBS\". Choose one of: Berner Kantonalbank, No company.")]
    [InlineData("""{"state":"closed"}""", "There is no state \"closed\". Choose one of: open, won, lost, all.")]
    [InlineData("""{"lossReason":"weather"}""", "There is no reason \"weather\". Choose one of: ")]
    [InlineData("""{"owner":"3f2504e0-4f89-11d3-9a0c-0305e82c3301"}""", "There is no colleague \"3f2504e0-4f89-11d3-9a0c-0305e82c3301\".")]
    [InlineData("""{"owner":"René"}""", "There is no colleague")]
    [InlineData("""{"groupBy":"country"}""", "There is no group \"country\"")]
    [InlineData("""{"sort":"best"}""", "There is no sort \"best\"")]
    public async Task AWordNobodyKnowsIsRefused_NotAnsweredWithNothing(string question, string words)
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        (await RefusedAsync(team.Rep, "deals", JsonDocument.Parse(question).RootElement)).Should().StartWith(words);
    }

    [Fact]
    public async Task AQuestionThatCannotBeReadIsRefused()
    {
        await using var team = await OpenAsync();
        await RefusedAsync(team.Rep, "deals", new { words = new string('a', 101) }, "invalid");
        await RefusedAsync(team.Rep, "deals", new { ids = Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()) }, "invalid");
        await RefusedAsync(team.Rep, "deals", new { state = "won", groupBy = "loss_reason" }, "invalid");
        foreach (var turned in new object[] { new { amountFrom = 2, amountTo = 1 }, new { closesFrom = "2027-02-01", closesTo = "2027-01-01" }, new { closedFrom = "2026-02-01", closedTo = "2026-01-01" }, new { createdFrom = "2026-02-01", createdTo = "2026-01-01" } })
            (await RefusedAsync(team.Rep, "deals", turned, "invalid")).Should().EndWith("are the wrong way round.");
        (await team.Rep.PostAsync("/api/assistant/look/deals", Body(new { stag = "Tour" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a filter spelt wrongly would be left out");
        (await team.Rep.PostAsync("/api/assistant/look/deals", Body(new { closesTo = "soon" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    /// <summary>On both hosts: every filter alone, and what it has to leave.</summary>
    private static async Task FiltersAsync(ClubTeam team)
    {
        await SeedAsync(team);
        var club = await team.App.Services.Read(db => db.Deals.Single(d => d.Name == "Summer party").Id);
        await team.App.ChangeAsync(db => db.Activities.AddRange(
            new Activity { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, DealId = club, Type = "call", OccurredAtUtc = Now.AddDays(-4), CreatedAtUtc = Now.AddDays(-4) },
            new Activity { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, DealId = club, Type = "note", OccurredAtUtc = Now.AddDays(-1), CreatedAtUtc = Now.AddDays(-1) }));
        async Task Leaves(object question, params string[] deals) =>
            Names(await LookAsync(team.Rep, "deals", question)).Should().BeEquivalentTo(deals, JsonSerializer.Serialize(question, Json));

        await Leaves(new { words = "ZOE birthday" }, "Birthday");
        await Leaves(new { words = "koniz" }, "Company year");
        await Leaves(new { words = "party tour" });
        await Leaves(new { owner = "me" }, "Company year", "Birthday");
        await Leaves(new { owner = team.RepId }, "Company year", "Birthday");
        await Leaves(new { owner = team.OwnerId }, "Alpine wedding", "From before ids", "From another tool", "Summer party");
        await Leaves(new { owner = "Nobody", state = "won" }, "Family membership", "Won by its stage");
        await Leaves(new { stage = "TOUR " }, "Birthday");
        await Leaves(new { stage = "enquiry" }, "Alpine wedding", "Company year", "From before ids");
        await Leaves(new { company = "berner kantonalbank" }, "Company year");
        await Leaves(new { amountFrom = 999, amountTo = 1000 }, "Alpine wedding", "Summer party");
        await Leaves(new { currency = "eur" }, "Company year");
        await Leaves(new { closesFrom = WorkspaceToday.ToString("yyyy-MM-dd") }, "Alpine wedding");
        await Leaves(new { closesTo = WorkspaceToday.AddDays(-1).ToString("yyyy-MM-dd") }, "Company year");
        await Leaves(new { closedFrom = Day(-2) }, "Family membership", "Winter ball");
        await Leaves(new { closedTo = Day(-3), sort = "oldest" }, "Spring ball", "Autumn ball");
        await Leaves(new { createdFrom = Day(-9) });
        await Leaves(new { createdTo = Day(-10), pipeline = "events" }, "Summer party");
        await Leaves(new { quietSince = Day(-1), owner = "nobody" }, "Birthday", "From before ids", "From another tool");
        await Leaves(new { lossReason = "expensive" }, "Winter ball");
        await Leaves(new { lossReason = "timing" }, "Spring ball");
        await Leaves(new { ids = new[] { club, Guid.NewGuid() } }, "Summer party");

        var one = (await LookAsync(team.Rep, "deals", new { ids = new[] { club }, sort = "quiet" })).GetProperty("items")[0];
        one.GetProperty("lastContact").GetString().Should().Be($"{Day(-4)}, call, René Rep; last note on {Day(-1)}, René Rep, which may tell of a call or a visit", "a note is not a talk");
        one.GetProperty("quietSince").GetString().Should().Be(Day(-1), "but something happened");
        one.GetProperty("stage").GetString().Should().Be("Proposal");
    }

    /// <summary>On both hosts: whose a deal is that nobody was given, and when somebody last spoke with the person it is for.</summary>
    private static async Task PeopleAsync(ClubTeam team)
    {
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            Guid Named(string name) => db.Deals.Single(d => d.Name == name).Id;
            var lead = new Lead { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = "Asked for a party", Email = "party@example.com", Status = "Signed", IsConverted = true, ConvertedToDealId = Named("Summer party"), CreatedAtUtc = Now };
            db.Leads.Add(lead);
            Talk("call", 9, a => a.ContactId = db.Contacts.Single().Id);
            Talk("meeting", 6, a => a.LeadId = lead.Id);
            Talk("note", 1, a => a.DealId = Named("Birthday"));
            Talk("email", 3, a => { a.ContactId = db.Contacts.Single().Id; a.DealId = Named("The founder's secret"); });

            void Talk(string type, int daysAgo, Action<Activity> on)
            {
                var talk = new Activity { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Type = type, OccurredAtUtc = Now.AddDays(-daysAgo), CreatedAtUtc = Now };
                on(talk);
                db.Activities.Add(talk);
            }
        });

        var all = (await LookAsync(team.Rep, "deals", new { groupBy = "owner", take = 50 }));
        all.GetProperty("givenToNobody").GetInt32().Should().Be(4);
        all.GetProperty("groups").EnumerateArray().Select(g => $"{g.GetProperty("key")} {g.GetProperty("count")}, {g.GetProperty("givenToNobody")} of nobody").Should().Equal("Olga Owner 4, 3 of nobody", "René Rep 2, 1 of nobody");
        var deals = all.GetProperty("items").EnumerateArray().ToDictionary(d => d.GetProperty("name").GetString()!);
        (deals["Birthday"].GetProperty("owner").GetString(), deals["Birthday"].GetProperty("madeBy").GetString()).Should().Be((null, "René Rep"));
        (deals["Company year"].GetProperty("owner").GetString(), deals["Company year"].GetProperty("madeBy").GetString()).Should().Be(("René Rep", null));
        deals["Birthday"].GetProperty("lastContact").GetString().Should().Be($"{Day(-9)}, call, Olga Owner; last note on {Day(-1)}, Olga Owner, which may tell of a call or a visit", "with the contact; the e-mail is on somebody else's private deal");
        deals["Summer party"].GetProperty("lastContact").GetString().Should().Be($"{Day(-6)}, meeting, Olga Owner", "with the lead it came from");
        deals["Alpine wedding"].GetProperty("lastContact").GetString().Should().Be("no call, meeting or e-mail written down");
        (await LookAsync(team.Owner, "deals", new { words = "birthday" })).GetProperty("items")[0].GetProperty("lastContact").GetString().Should().Be($"{Day(-3)}, e-mail, entered by Olga Owner, direction not known; last note on {Day(-1)}, Olga Owner, which may tell of a call or a visit");
    }

    [Fact]
    public async Task ADealSaysWhoseItIs_AndWhenSomebodyLastSpokeWithTheirCustomer()
    {
        await using var team = await OpenAsync();
        await PeopleAsync(team);
    }

    [SqlServerFact]
    public Task ADealSaysWhoseItIs_AndWhenSomebodyLastSpokeWithTheirCustomer_OnSqlServer() => OnSqlServerAsync(PeopleAsync);

    /// <summary>On both hosts: the company of a deal's contact, since when a deal is where it is and by whom, and what closes after the days that were asked for.</summary>
    private static async Task WholeAsync(ClubTeam team)
    {
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            var bakery = new Company { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Boulangerie Seeblick", Location = "Neuchâtel", CreatedAtUtc = Now };
            db.Companies.Add(bakery);
            db.Contacts.Single().CompanyId = bakery.Id;
            Moved("Alpine wedding", null, "Enquiry", 10, team.OwnerId);
            Moved("Birthday", null, "Enquiry", 10, team.OwnerId);
            Moved("Birthday", "Enquiry", "Tour", 6, team.RepId);

            void Moved(string deal, string? from, string to, int daysAgo, Guid by) => db.DealStageChanges.Add(new DealStageChange
            {
                Id = Guid.NewGuid(), DealId = db.Deals.Single(d => d.Name == deal).Id, FromStageName = from, ToStageName = to, ToDealStageId = db.DealStages.Single(s => s.Name == to).Id, ChangedByUserId = by, ChangedAtUtc = Now.AddDays(-daysAgo),
            });
        });

        var birthday = (await LookAsync(team.Rep, "deals", new { words = "neuchatel" })).GetProperty("items")[0];
        birthday.GetProperty("name").GetString().Should().Be("Birthday");
        (birthday.GetProperty("company").GetString(), birthday.GetProperty("companyIs").GetString(), birthday.GetProperty("town").GetString()).Should().Be(("Boulangerie Seeblick", "their contact's", "Neuchâtel"));
        (birthday.GetProperty("inStageSince").GetString(), birthday.GetProperty("daysInStage").GetInt32(), birthday.GetProperty("movedBy").GetString()).Should().Be((Day(-6), 6, "René Rep"));
        Names(await LookAsync(team.Rep, "deals", new { company = "Boulangerie Seeblick" })).Should().Equal("Birthday");
        (await LookAsync(team.Rep, "deals", new { words = "company year" })).GetProperty("items")[0].GetProperty("companyIs").ValueKind.Should().Be(JsonValueKind.Null, "it names its company itself");

        var yesterday = await LookAsync(team.Rep, "deals", new { closesTo = WorkspaceToday.AddDays(-1).ToString("yyyy-MM-dd"), currency = "CHF" });
        yesterday.GetProperty("total").GetInt32().Should().Be(0);
        var later = yesterday.GetProperty("later");
        (later.GetProperty("count").GetInt32(), Sum(later)["CHF"], later.GetProperty("next").GetString()).Should().Be((1, 1000m, $"{WorkspaceToday.AddDays(3):yyyy-MM-dd}"));
        (await LookAsync(team.Rep, "deals", new { take = 0 })).GetProperty("items").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ADealSaysWithWhichCompanyItIs_AndSinceWhenItIsWhereItIs()
    {
        await using var team = await OpenAsync();
        await WholeAsync(team);
    }

    [SqlServerFact]
    public Task ADealSaysWithWhichCompanyItIs_AndSinceWhenItIsWhereItIs_OnSqlServer() => OnSqlServerAsync(WholeAsync);

    [Fact]
    public async Task WhereNothingIsFound_ItSaysWhatIsNeverShown()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        const string hidden = "A deal that a colleague marked as private is never shown or counted here.";
        async Task<string?> Note(HttpClient who, object question) => (await LookAsync(who, "deals", question)).GetProperty("note").GetString();

        // The same sentence whether there is one or not, or it would tell that there is.
        (await Note(team.Rep, new { words = "secret" })).Should().Be(hidden);
        (await Note(team.Rep, new { words = "nothing of the kind" })).Should().EndWith(hidden);
        (await Note(team.Rep, new { words = "secret", owner = "me" })).Should().BeNull("one's own are never hidden from oneself");
        (await Note(team.Rep, new { })).Should().BeNull();
        (await Note(team.Owner, new { words = "sauna" })).Should().BeNull("the owner sees all of them");
        // A currency there is, which the other filters leave nobody with, is not one that nobody knows.
        (await Note(team.Owner, new { currency = "EUR", state = "won" })).Should().Be("There are deals in this currency, but none that the other filters leave.");
        (await RefusedAsync(team.Rep, "deals", new { currency = "GBP" })).Should().StartWith("There is no currency \"GBP\". Choose one of: CHF, EUR.");
        (await Note(team.Owner, new { lossReason = "expensive", closedTo = Day(-5) })).Should().Be("There are deals that were lost for this reason, but none that the other filters leave.");
    }

    [Fact]
    public async Task WhatIsCalledDifferentlyInEachLanguageIsAskedInSeveralWordings()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        Names(await LookAsync(team.Rep, "deals", new { words = new[] { "wedding", "Hochzeit", "birthday" } })).Should().BeEquivalentTo("Alpine wedding", "Birthday");
        (await RefusedAsync(team.Rep, "deals", new { words = Enumerable.Repeat("wedding", 7) }, "invalid")).Should().Be("Give at most 6 wordings.");
    }

    [Fact]
    public async Task ADealIsQuietWhenTheBoardSaysSo()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            (db.Pipelines.Single(p => p.Name == "Memberships").StaleDealDays, db.Pipelines.Single(p => p.Name == "Events").StaleDealDays) = (45, 30);
            foreach (var deal in db.Deals) deal.CreatedAtUtc = Now.AddDays(deal.Name is "Birthday" or "Alpine wedding" ? -50 : -40);
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, DealId = db.Deals.Single(d => d.Name == "Alpine wedding").Id, Type = "note", OccurredAtUtc = Now.AddDays(-2), CreatedAtUtc = Now });
        });

        var quiet = await LookAsync(team.Rep, "deals", new { quiet = true });
        Names(quiet).Should().Equal(["Birthday", "Summer party"], "the longest first");
        quiet.GetProperty("state").GetString().Should().Be("open");
        quiet.GetProperty("quietAfter").ToString().Should().Be("""{"Memberships":"45 days","Events":"30 days"}""");
        Names(await LookAsync(team.Rep, "deals", new { quiet = false })).Should().BeEquivalentTo("Alpine wedding", "Company year", "From before ids", "From another tool");
        foreach (var pipeline in (await LookAsync(team.Rep, "deals", new { groupBy = "pipeline" })).GetProperty("groups").EnumerateArray())
        {
            using var board = await ClaudeDoor.JsonAsync(await team.Rep.GetAsync($"/api/deals/board?pipelineId={pipeline.GetProperty("id").GetString()}"));
            (await LookAsync(team.Rep, "deals", new { quiet = true, pipeline = pipeline.GetProperty("id").GetString() })).GetProperty("total").GetInt32()
                .Should().Be(board.RootElement.GetProperty("summary").GetProperty("stale").GetInt32());
        }
        (await RefusedAsync(team.Rep, "deals", new { quiet = true, state = "lost" }, "invalid")).Should().Be("Only an open deal goes quiet. Leave the state out.");

        await team.App.ChangeAsync(db => db.Pipelines.Single(p => p.Name == "Events").StaleDealDays = 0);
        var never = await LookAsync(team.Rep, "deals", new { quiet = true });
        Names(never).Should().Equal("Birthday");
        never.GetProperty("quietAfter").GetProperty("Events").GetString().Should().Be("never");
    }

    [Fact]
    public async Task ABiggerNumberOfEurosIsNotTakenForMoreMoney()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        Names(await LookAsync(team.Owner, "deals", new { sort = "amount" })).Should().Equal(
            "The founder's secret", "Alpine wedding", "Summer party", "Birthday", "From before ids", "Company year", "From another tool");
    }

    private static string Day(int days) => ACI.Application.Common.RegionalSettings.TodayIn(
        ACI.Application.Common.RegionalSettings.ZoneOf(null), Now.AddDays(days)).ToString("yyyy-MM-dd");

    [Fact]
    public async Task EachFilterLeavesWhatItSays()
    {
        await using var team = await OpenAsync();
        await FiltersAsync(team);
    }

    [SqlServerFact]
    public Task EachFilterLeavesWhatItSays_OnSqlServer() => OnSqlServerAsync(FiltersAsync);

    [Fact]
    public async Task ThePagesHoldEveryDealOnce_EvenWhenAllCloseOnTheSameDay()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db => db.Deals.AddRange(Enumerable.Range(1, 45).Select(n => new Deal
        {
            Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = $"Deal {n}", Amount = n % 3, Value = "", Currency = "CHF",
            ExpectedCloseDateUtc = WorkspaceToday, CreatedAtUtc = Now.AddDays(-n % 4),
        })));

        foreach (var sort in new[] { "closing", "amount", "newest", "oldest", "quiet" })
        {
            var seen = new List<string>();
            for (var page = 1; page <= 4; page++) seen.AddRange(Names(await LookAsync(team.Rep, "deals", new { sort, page, take = 15 })));
            seen.Should().HaveCount(45, sort).And.OnlyHaveUniqueItems(sort);
        }
        Names(await LookAsync(team.Rep, "deals", new { take = 1000 })).Should().HaveCount(45, "a hundred at most");
        Names(await LookAsync(team.Rep, "deals", new { })).Should().HaveCount(20);
    }

    [Fact]
    public async Task TheGroupsHavePagesToo()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db => db.Companies.AddRange(Enumerable.Range(1, 120).Select(n =>
        {
            var firm = new Company { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = $"Firm {n:000}", CreatedAtUtc = Now };
            db.Deals.Add(new Deal { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = $"Deal {n}", Value = "", CompanyId = firm.Id, CreatedAtUtc = Now, ExpectedCloseDateUtc = WorkspaceToday.AddMonths(-n) });
            return firm;
        })));

        var seen = new List<string?>();
        foreach (var (page, more) in new[] { (1, (int?)70), (2, 20), (3, null) })
        {
            var answer = await LookAsync(team.Rep, "deals", new { groupBy = "company", page });
            answer.GetProperty("total").GetInt32().Should().Be(120);
            (answer.GetProperty("moreGroups").ValueKind == JsonValueKind.Null ? (int?)null : answer.GetProperty("moreGroups").GetInt32()).Should().Be(more, $"page {page}");
            seen.AddRange(Keys(answer));
        }
        seen.Should().HaveCount(120).And.BeInAscendingOrder().And.OnlyHaveUniqueItems();
        Keys(await LookAsync(team.Rep, "deals", new { groupBy = "company", page = 2, take = 20 })).Should().Equal(seen.Take(50), "with a list, the page is the list's");

        var newest = Keys(await LookAsync(team.Rep, "deals", new { groupBy = "month" })).ToList();
        var before = Keys(await LookAsync(team.Rep, "deals", new { groupBy = "month", page = 2 })).ToList();
        before.Concat(newest).Should().BeInAscendingOrder().And.HaveCount(100, "the newest months come on the first page");
    }

    [Fact]
    public async Task ADayIsTheWorkspacesDay()
    {
        // Half past eleven on New Year's Eve in London is the new year in Zurich.
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db => db.Deals.Add(new Deal
        {
            Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = "New Year's Eve", Amount = 100, Value = "", Currency = "CHF", IsWon = true,
            CreatedAtUtc = Now.AddYears(-3), ClosedAtUtc = new DateTime(2025, 12, 31, 23, 30, 0, DateTimeKind.Utc),
        }));

        (await LookAsync(team.Rep, "deals", new { closedTo = "2025-12-31" })).GetProperty("total").GetInt32().Should().Be(0);
        var year = await LookAsync(team.Rep, "deals", new { closedFrom = "2026-01-01", closedTo = "2026-01-01", state = "won", groupBy = "month", take = 5 });
        year.GetProperty("groups")[0].GetProperty("key").GetString().Should().Be("2026-01");
        year.GetProperty("monthOf").GetString().Should().Be("closedOn");
        year.GetProperty("items")[0].GetProperty("closedOn").GetString().Should().Be("2026-01-01");
    }

    [Fact]
    public async Task ClaudeIsNotGivenWhatIsWrittenInADeal_NorAnythingWhileSalesIsOff()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        var claude = await team.App.ClaudeAsync(team.Owner, team.Org);

        var all = (await LookAsync(claude, "deals", new { state = "all", take = 100 })).ToString();
        all.Should().Contain("The founder's secret").And.NotContain("Nobody may know");

        await team.App.ChangeAsync(db => db.Organizations.Single().SalesModuleOff = true);
        foreach (var what in new[] { "deals", "leads" })
        {
            var refused = await claude.PostAsync($"/api/assistant/look/{what}", Body(new { }));
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, what);
            (await refused.Content.ReadAsStringAsync()).Should().Contain("Module.Off");
        }
    }
}
