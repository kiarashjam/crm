using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.ClubTeam;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>The leads as Claude looks through them: who waits, who was lost and why, where they came from.</summary>
public class AssistantLeadsTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static string Day(int days) => RegionalSettings.TodayIn(RegionalSettings.ZoneOf(null), Now.AddDays(days)).ToString("yyyy-MM-dd");

    /// <summary>Leads at every point: waiting, being worked, lost in two ways, turned down, and one who became a customer.</summary>
    private static Task SeedAsync(ClubTeam team) => team.App.ChangeAsync(db =>
    {
        foreach (var (name, order) in new[] { ("New", 1), ("Contacted", 2), ("Contract Pending", 3), ("Lost / Not Interested", 4) })
            db.LeadStatuses.Add(new LeadStatus { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = name, DisplayOrder = order });
        db.LeadSources.Add(new LeadSource { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = "Fair", DisplayOrder = 1 });
        var bank = new Company { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Crédit Alpin", CreatedAtUtc = Now };
        var (vip, golf) = (Tag("VIP"), Tag("Golf"));
        db.AddRange(bank, vip, golf);

        // Nobody has answered these two.
        Lead("Waits longest", "New", 9, l => { l.FirstResponseDueAtUtc = Now.AddDays(-8); l.Source = "Website"; l.City = "Genève"; l.LeadScore = 10; l.Phone = "+41 22 555 01 01"; });
        Lead("Waits too", "New", 2, l => { l.FirstResponseDueAtUtc = Now.AddDays(1); l.Source = "Website"; l.AssignedToUserId = team.RepId; l.City = "Zürich"; Wears(l, vip); });
        // An imported one has no clock, so nobody is waiting for an answer.
        Lead("Imported", "New", 30, l => { l.City = " "; l.UserId = team.RepId; });
        Lead("Called twice", "Contacted", 20, l => { l.FirstResponseAtUtc = Now.AddDays(-19); l.FirstResponseDueAtUtc = Now.AddDays(-19); l.LastContactedAt = Now.AddDays(-5); l.CompanyId = bank.Id;
            l.AssignedToUserId = team.RepId; l.PipelineState = """{"outreachStatus":"contacted","contactOutcome":"follow_up"}"""; l.LeadScore = 80; Wears(l, vip); Wears(l, golf); });
        Lead("Said yes", "Contract Pending", 40, l => { l.LastContactedAt = Now.AddDays(-1); l.Source = "Referral"; l.ContactPersonName = "Ueli Örtli"; l.Phone = "+41 31 555 02 02"; l.ContactPersonPhone = "+41 79 555 03 03"; l.ContactPersonEmail = "ueli@example.com";
            l.PipelineState = """{"outreachStatus":"contacted","contactOutcome":"meeting_scheduled","meetingDate":"2026-01-10","meetingAttended":true,"stillInterested":true}"""; });
        Lead("Too expensive", "Contacted", 50, l => l.PipelineState = """{"stillInterested":false,"dropoutReason":"not_within_budget"}""");
        Lead("Turned down", "Lost / Not Interested", 60, l => l.PipelineState = """{"contractStatus":"profile_rejected","rejectionReason":"other","rejectionReasonOther":"Two members were against it"}""");
        Lead("Lost by a click", "Lost / Not Interested", 70, l => l.AssignedToUserId = team.OwnerId);
        Lead("Is a member now", "Signed", 80, l => { l.IsConverted = true; l.ConvertedAtUtc = Now.AddDays(-3); l.Source = "website"; });

        Tag Tag(string name) => new() { Id = Guid.NewGuid(), OrganizationId = team.Org, OwnerUserId = team.OwnerId, Name = name, CreatedAtUtc = Now, UpdatedAtUtc = Now };
        void Wears(Lead lead, Tag tag) => db.RecordTags.Add(new RecordTag
        {
            Id = Guid.NewGuid(), OrganizationId = team.Org, OwnerUserId = team.OwnerId, TagId = tag.Id, EntityType = RecordTypes.Lead, RecordId = lead.Id, CreatedAtUtc = Now,
        });
        void Lead(string name, string status, int daysAgo, Action<Lead> more)
        {
            var lead = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Status = status, CreatedAtUtc = Now.AddDays(-daysAgo) };
            more(lead);
            db.Leads.Add(lead);
        }
    });

    private static IEnumerable<string> Names(JsonElement answer) => answer.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("name").GetString()!);

    private static Dictionary<string, int> Groups(JsonElement answer) =>
        answer.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("key").GetString()!, g => g.GetProperty("count").GetInt32());

    /// <summary>On both hosts: every filter alone, and what it has to leave.</summary>
    private static async Task FiltersAsync(ClubTeam team)
    {
        await SeedAsync(team);
        async Task Leaves(object question, params string[] leads) =>
            Names(await LookAsync(team.Reader, "leads", question)).Should().BeEquivalentTo(leads, JsonSerializer.Serialize(question, Json));

        await Leaves(new { }, "Waits longest", "Waits too", "Imported", "Called twice", "Said yes");
        await Leaves(new { state = "lost" }, "Too expensive", "Turned down", "Lost by a click");
        await Leaves(new { state = "converted" }, "Is a member now");
        await Leaves(new { waitingOnly = true }, "Waits longest", "Waits too");
        await Leaves(new { notCalled = true }, "Waits longest", "Waits too", "Imported");
        await Leaves(new { from = Day(-90), notCalled = true }, "Waits longest", "Waits too", "Imported");
        await Leaves(new { words = "credit twice" }, "Called twice");
        await Leaves(new { words = "ortli" }, "Said yes");
        await Leaves(new { words = "geneve" }, "Waits longest");
        await Leaves(new { statuses = new[] { "lost / not interested", "SIGNED" } }, "Turned down", "Lost by a click", "Is a member now");
        await Leaves(new { sources = new[] { "website" } }, "Waits longest", "Waits too");
        await Leaves(new { sources = new[] { "Fair" } });
        await Leaves(new { steps = new[] { "outreach" } }, "Waits longest", "Waits too", "Imported", "Called twice");
        await Leaves(new { steps = new[] { "Contract" }, state = "all" }, "Said yes", "Turned down");
        await Leaves(new { owner = "nobody" }, "Waits longest", "Imported", "Said yes");
        await Leaves(new { owner = team.RepId }, "Waits too", "Called twice", "Imported");
        await Leaves(new { from = Day(-60), to = Day(-50) }, "Too expensive", "Turned down");
        await Leaves(new { quietSince = Day(-4) }, "Waits longest", "Imported", "Called twice");
        await Leaves(new { lossReason = "fee" }, "Too expensive");
        await Leaves(new { lossReason = "two members were against it" }, "Turned down");
        await Leaves(new { lossReason = "No reason given" }, "Lost by a click");
        await Leaves(new { town = "geneve" }, "Waits longest");
        await Leaves(new { tag = "vip" }, "Waits too", "Called twice");
        Names(await LookAsync(team.Rep, "leads", new { owner = "me" })).Should().BeEquivalentTo(["Waits too", "Called twice", "Imported"], "what he imported is his until somebody is given it");

        var waiting = await LookAsync(team.Rep, "leads", new { waitingOnly = true });
        Names(waiting).Should().Equal(["Waits longest", "Waits too"], "who waits longest comes first");
        waiting.GetProperty("neverContacted").GetInt32().Should().Be(2);
        waiting.GetProperty("items")[0].GetProperty("aloneSince").ValueKind.Should().Be(JsonValueKind.Null, "the list goes by how long they wait, and not by the last talk");
        (await LookAsync(team.Rep, "leads", new { })).GetProperty("neverContacted").ValueKind.Should().Be(JsonValueKind.Null, "all others are only read where the question is about it");
        Names(await LookAsync(team.Rep, "leads", new { quietSince = Day(-4) })).Should().Equal(["Imported", "Waits longest", "Called twice"], "and whom nobody has spoken to for longest");
        var alone = await LookAsync(team.Rep, "leads", new { sort = "last_contact" });
        Names(alone).Should().Equal(["Imported", "Waits longest", "Called twice", "Waits too", "Said yes"], "whoever came the day before yesterday was not left alone for longer than somebody nobody called for five days");
        alone.GetProperty("items").EnumerateArray().Select(l => l.GetProperty("aloneSince").GetString()).Should().Equal(Day(-30), Day(-9), Day(-5), Day(-2), Day(-1));
        alone.GetProperty("neverContacted").GetInt32().Should().Be(3);
        var best = await LookAsync(team.Rep, "leads", new { sort = "score", take = 2 });
        Names(best).Should().Equal("Called twice", "Waits longest");
        best.GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null, "nobody else has as many points as the last one");
        var equals = await LookAsync(team.Rep, "leads", new { sort = "score", take = 3 });
        Names(equals).Should().Equal(["Called twice", "Waits longest", "Imported"], "among equals whoever was left alone for longest comes first");
        equals.GetProperty("items")[2].GetProperty("aloneSince").GetString().Should().Be(Day(-30));
        equals.GetProperty("note").GetString().Should().Be("3 of these leads have no score, like the last one shown, and 2 of those are not shown: do not call the ones shown the best of them, the score does not say which is better.");
        equals.GetProperty("order").GetString().Should().Be("The highest score first, and among equals whoever was left alone for longest.");
        (await LookAsync(team.Rep, "leads", new { sort = "score", take = 3, page = 2 })).GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null, "after the last one there are no others");
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "tag" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["VIP"] = 2, ["Golf"] = 1, ["No tag"] = 3 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "source", state = "all" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["Website"] = 3, ["Referral"] = 1, ["No source"] = 5 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "loss_reason" })).Should().BeEquivalentTo(
            new Dictionary<string, int> { ["Membership Fee Considered Too High"] = 1, ["Two members were against it"] = 1, ["No reason given"] = 1 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "step" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["Outreach"] = 4, ["Contract"] = 1 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "town" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["Genève"] = 1, ["Zürich"] = 1, ["No town"] = 3 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "month", state = "all" })).Values.Sum().Should().Be(9, "all who came, whatever became of them");

        var number = await LookAsync(team.Rep, "leads", new { take = 0 });
        (number.GetProperty("total").GetInt32(), number.GetProperty("items").ValueKind).Should().Be((5, JsonValueKind.Null), "who asks how many needs no list");
        (await LookAsync(team.Rep, "leads", new { owner = "nobody", statuses = new[] { "New" } })).GetProperty("allHave").ToString()
            .Should().Contain("\"status\":\"New\"").And.Contain("\"owner\":\"nobody\"").And.NotContain("source", "one of them has a source");
    }

    [Fact]
    public async Task EachFilterLeavesWhatItSays()
    {
        await using var team = await OpenAsync();
        await FiltersAsync(team);
    }

    [SqlServerFact]
    public Task EachFilterLeavesWhatItSays_OnSqlServer() => OnSqlServerAsync(FiltersAsync);

    [Fact]
    public async Task TheSameQuestionHasTheSameNumber_WithGroupsAndWithout()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        foreach (var question in new object[] { new { }, new { owner = team.RepId }, new { owner = "me", state = "all" }, new { quietSince = Day(-4) }, new { statuses = new[] { "Contacted" } }, new { from = Day(-60) }, new { lossReason = "fee" }, new { words = "e" } })
        {
            var asked = JsonSerializer.SerializeToElement(question, Json).EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
            var total = (await LookAsync(team.Rep, "leads", asked)).GetProperty("total").GetInt32();
            foreach (var groupBy in new[] { "status", "source", "owner", "month", "step", "town" })
            {
                asked["groupBy"] = groupBy;
                var grouped = await LookAsync(team.Rep, "leads", asked);
                grouped.GetProperty("total").GetInt32().Should().Be(total, JsonSerializer.Serialize(asked, Json));
                Groups(grouped).Values.Sum().Should().Be(total);
            }
        }

        // What else there is stands beside the open ones.
        (await LookAsync(team.Rep, "leads", new { })).GetProperty("otherStates").ToString().Should().Be("""{"lost":3,"converted":1}""");
        (await LookAsync(team.Rep, "leads", new { sources = new[] { "website" } })).GetProperty("otherStates").ToString().Should().Be("""{"converted":1}""");
        (await LookAsync(team.Rep, "leads", new { from = Day(-90), notCalled = true })).GetProperty("otherStates").ValueKind.Should().Be(JsonValueKind.Object, "whom to call is asked of the open ones, also of a period");
        (await LookAsync(team.Rep, "leads", new { from = Day(-90), state = "open" })).GetProperty("otherStates").EnumerateObject().Select(s => s.Name).Should().BeEquivalentTo("lost", "converted");
        foreach (var asked in new object[] { new { from = Day(-60) }, new { statuses = new[] { "New" } }, new { state = "lost" } })
            (await LookAsync(team.Rep, "leads", asked)).GetProperty("otherStates").ValueKind.Should().Be(JsonValueKind.Null);
    }

    /// <summary>On both hosts: whose a lead is, by the one rule of the app's My work, in the list, its numbers, its groups and its pages.</summary>
    private static async Task WhoseAsync(ClubTeam team)
    {
        await SeedAsync(team);
        static int Of(JsonElement of, string field = "givenToNobody") => of.GetProperty(field).GetInt32();
        static IEnumerable<string> Owners(JsonElement answer) => answer.GetProperty("groups").EnumerateArray().Select(g => $"{g.GetProperty("key")} {g.GetProperty("count")}, {g.GetProperty("givenToNobody")} of nobody");

        foreach (var person in new[] { team.Owner, team.Rep, team.Reader })
        {
            using var work = await ClaudeDoor.JsonAsync(await person.GetAsync("/api/work-queue"));
            var mine = await LookAsync(person, "leads", new { owner = "me", state = "all" });
            mine.GetProperty("items").EnumerateArray().Where(l => l.GetProperty("state").GetString() != "converted").Select(l => l.GetProperty("name").GetString())
                .Should().BeEquivalentTo(work.RootElement.GetProperty("leads").EnumerateArray().Select(l => l.GetProperty("name").GetString()));
        }

        var his = await LookAsync(team.Rep, "leads", new { owner = "me" });
        (Of(his, "total"), Of(his)).Should().Be((3, 1), "one of them he only made");
        var leads = his.GetProperty("items").EnumerateArray().ToDictionary(l => l.GetProperty("name").GetString()!, l => (l.GetProperty("owner").GetString(), l.GetProperty("madeBy").GetString()));
        (leads["Imported"], leads["Waits too"]).Should().Be(((null, "René Rep"), ("René Rep", null)));
        Names(await LookAsync(team.Owner, "leads", new { owner = "me" })).Should().BeEquivalentTo("Waits longest", "Said yes");

        // Whoever waits, was not called or stands on the next page is counted in the same way.
        foreach (var (question, names, toNobody) in new (object, string[], int)[]
        {
            (new { owner = "me", waitingOnly = true }, ["Waits too"], 0), (new { owner = "me", notCalled = true }, ["Waits too", "Imported"], 1),
            (new { owner = "me", quietSince = Day(-4) }, ["Imported", "Called twice"], 1), (new { owner = "me", sort = "oldest", take = 2, page = 2 }, ["Waits too"], 1),
        })
        {
            var answer = await LookAsync(team.Rep, "leads", question);
            Names(answer).Should().Equal(names, JsonSerializer.Serialize(question, Json));
            Of(answer).Should().Be(toNobody, JsonSerializer.Serialize(question, Json));
        }

        var open = await LookAsync(team.Reader, "leads", new { groupBy = "owner" });
        Of(open).Should().Be(3);
        Owners(open).Should().Equal("René Rep 3, 1 of nobody", "Olga Owner 2, 2 of nobody");
        var everyone = await LookAsync(team.Reader, "leads", new { groupBy = "owner", state = "all" });
        Owners(everyone).Should().Equal("Olga Owner 6, 5 of nobody", "René Rep 3, 1 of nobody");
        Of(everyone.GetProperty("groups")[0].GetProperty("outcome"), "converted").Should().Be(1);
        (await LookAsync(team.Reader, "leads", new { groupBy = "status" })).GetProperty("groups")[0].GetProperty("givenToNobody").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task SomebodysLeadsAreThoseTheyWereGiven_AndThoseTheyMadeAndGaveToNobody()
    {
        await using var team = await OpenAsync();
        await WhoseAsync(team);
    }

    [SqlServerFact]
    public Task SomebodysLeadsAreThoseTheyWereGiven_AndThoseTheyMadeAndGaveToNobody_OnSqlServer() => OnSqlServerAsync(WhoseAsync);

    /// <summary>On both hosts: who asked for something, by what they wrote and by what the team wrote down of a talk, and by nothing else.</summary>
    private static async Task WishesAsync(ClubTeam team)
    {
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            Lead Named(string name) => db.Leads.Single(l => l.Name == name);
            Named("Waits longest").Description = "Sucht einen Raum für die Hochzeit der Tochter im September.";
            Named("Imported").Description = "A wedding in June, for eighty guests.";
            // Nothing of this is a wish: a source, a company, and what kind of entry it is.
            (Named("Called twice").Source, db.Companies.Single().Name) = ("Wedding fair in June", "Restaurant du Lac");
            Entry("Called twice", "meeting", -4, "First talk", "He would like a larger room.");
            Entry("Called twice", "email", -3, "Your wedding in June", "Our offers for a wedding in June.", ActivityFacts.Outbound);
            Entry("Called twice", "call", 2, "Ask her about the wedding in June", null);
            Entry("Waits too", "note", -3, "Phone call", "Would like to have the wedding here, in June.");
            Entry("Waits too", "note", -9, "Phone call", "Perhaps a wedding in June.");
            Entry("Imported", "call", -20, "Call", "They only talked about the terrace.");
            // Typed on the website, for a meeting that is still to come. The app wrote the rest.
            Entry("Said yes", "meeting", 10, "Requested: Meeting with Said yes (M1)",
                "Requested on the website. It waits for an answer: approve or decline it on the lead.\nWhen: Monday 7 June 2027, 10:00–10:45 (UTC+02:00)\nHow: In person, at the club\nMessage:\nCould we talk about a wedding in June?\nBooking reference: b1", request: "b1");
            // Who became a contact is still who they were, and what is on a private deal is for its own people.
            var member = new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Is a member now", Email = "now@example.com", CreatedAtUtc = Now };
            var deal = new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Secret", IsPrivate = true, CreatedAtUtc = Now };
            db.AddRange(member, deal);
            Named("Is a member now").ConvertedToContactId = member.Id;
            Entry("Is a member now", "note", -40, "Visit", "The wedding in June was lovely.", contact: member.Id);
            Entry("Turned down", "note", -1, "Visit", "A wedding in June would have been nice.", deal: deal.Id);

            void Entry(string lead, string type, int day, string title, string? text, string? direction = null, string? request = null, Guid? contact = null, Guid? deal = null)
            {
                var entry = new Activity
                {
                    Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, LeadId = contact == null ? Named(lead).Id : null, ContactId = contact, DealId = deal, Type = type, Direction = direction, Subject = title, Body = text,
                    OccurredAtUtc = Now.AddDays(day), CreatedAtUtc = Now,
                };
                db.Activities.Add(entry);
                if (request != null) db.MeetingBookings.Add(new MeetingBooking { Id = entry.Id, OrganizationId = team.Org, LeadId = Named(lead).Id, BookingId = request, Status = MeetingBookingStatuses.Requested, StartsAtUtc = entry.OccurredAtUtc, CreatedAtUtc = Now.AddDays(-2), UpdatedAtUtc = Now });
            }
        });
        Task<JsonElement> AskedAsync(HttpClient who, object askedFor, string? sort = null, string? state = null) => LookAsync(who, "leads", new { askedFor, sort, state });
        var wedding = new[] { "wedding", "Hochzeit" };

        var june = await AskedAsync(team.Rep, new[] { "wedding in June", "Hochzeit im Juni" });
        Names(june).Should().BeEquivalentTo(["Waits too", "Imported", "Said yes"], "September is not June, what we wrote is not theirs, and nobody has asked yet on the day after tomorrow");
        (june.GetProperty("total").GetInt32(), june.GetProperty("state").GetString(), june.GetProperty("otherStates").ToString(), june.GetProperty("askedLongAgo").GetInt32(), june.GetProperty("note").ValueKind)
            .Should().Be((3, "open", """{"converted":1}""", 0, JsonValueKind.Null), "whom to call is asked of the open ones");
        In(june, "Imported").Should().BeNull("they wrote it themselves");
        In(june, "Waits too").Should().Be($"note of {Day(-3)}, René Rep: Phone call. Would like to have the wedding here, in June.");
        In(june, "Said yes").Should().Be($"meeting of {Day(10)}, from outside: Could we talk about a wedding in June?");
        In(await AskedAsync(team.Rep, "wedding in June", state: "converted"), "Is a member now").Should().StartWith($"note of {Day(-40)}, René Rep");
        Names(await AskedAsync(team.Rep, "wedding in June", state: "all")).Should().NotContain("Turned down");
        Names(await AskedAsync(team.Owner, "wedding in June", state: "lost")).Should().Equal("Turned down");
        Names(await AskedAsync(team.Rep, wedding)).Should().BeEquivalentTo("Waits longest", "Waits too", "Imported", "Said yes");
        Names(await AskedAsync(team.Rep, "Hochzeiten")).Should().Equal(["Waits longest"], "another ending is the same word, and another language is not");
        // The words of the list itself stay names, and both have to fit.
        Names(await LookAsync(team.Rep, "leads", new { askedFor = wedding, words = "waits" })).Should().BeEquivalentTo("Waits longest", "Waits too");

        // Whom to call first: an old wish can be settled, however many points they have.
        await team.App.ChangeAsync(db => (db.Leads.Single(l => l.Name == "Imported").LeadScore, db.Leads.Single(l => l.Name == "Imported").CreatedAtUtc) = (90, Now.AddDays(-31)));
        var best = await AskedAsync(team.Rep, wedding, "score");
        Names(best).Should().Equal("Waits longest", "Waits too", "Said yes", "Imported");
        (best.GetProperty("askedLongAgo").GetInt32(), best.GetProperty("order").GetString()).Should().Be((1, "First those who asked for it in the last 30 days, then the others: each the highest score first, and among equals whoever was left alone for longest."));

        foreach (var (words, note) in new[]
        {
            ("restaurant", "No lead wrote this, and nobody wrote it down of one."),
            // The app wrote both, on the request of "Said yes".
            ("meeting on the website", "No lead wrote this, and nobody wrote it down of one. Leads with each word alone: \"meeting\" 0, \"website\" 0."),
            ("larger wedding", "No lead wrote this, and nobody wrote it down of one. Leads with each word alone: \"larger\" 1, \"wedding\" 4."),
        })
        {
            var none = await AskedAsync(team.Rep, words);
            (none.GetProperty("total").GetInt32(), none.GetProperty("note").GetString()).Should().Be((0, $"{note} Ask again in other words before you say that nobody wants it: people write in French, German and English."));
        }
        (await LookAsync(team.Rep, "leads", new { askedFor = wedding, owner = "me", sources = new[] { "Referral" } })).GetProperty("note").GetString().Should().Be("5 leads asked for it, open or not, but none that the filters leave.");
        (await RefusedAsync(team.Rep, "leads", new { askedFor = "!" }, "invalid")).Should().Be("Say in words what they asked for.");

        static string? In(JsonElement answer, string lead)
        {
            var row = answer.GetProperty("items").EnumerateArray().Single(l => l.GetProperty("name").GetString() == lead);
            return row.GetProperty("askedIn") is { ValueKind: JsonValueKind.Object } entry
                ? $"{entry.GetProperty("what")} of {RegionalSettings.TodayIn(RegionalSettings.ZoneOf(null), entry.GetProperty("when").GetDateTime()):yyyy-MM-dd}, {(entry.GetProperty("fromOutside").GetBoolean() ? "from outside" : entry.GetProperty("who"))}: {entry.GetProperty("text")}"
                : null;
        }
    }

    [Fact]
    public async Task WhoAskedForSomethingIsFound_ByWhatTheyWroteOrToldUs_AndNotByTheirCompanyOrTheirSource()
    {
        await using var team = await OpenAsync();
        await WishesAsync(team);
    }

    [SqlServerFact]
    public Task WhoAskedForSomethingIsFound_ByWhatTheyWroteOrToldUs_AndNotByTheirCompanyOrTheirSource_OnSqlServer() => OnSqlServerAsync(WishesAsync);

    /// <summary>On both hosts: whom nobody has phoned yet, and what became of the leads of each source.</summary>
    private static async Task SourcesAsync(ClubTeam team)
    {
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            Guid Named(string name) => db.Leads.Single(l => l.Name == name).Id;
            Call("Waits longest", "inbound", "no_answer");
            Call("Waits too", "outbound", "left_message");
            Call("Imported", "inbound", "connected");
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, LeadId = Named("Waits longest"), Type = "email", Direction = "outbound", OccurredAtUtc = Now, CreatedAtUtc = Now });

            var deal = new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "A year at the club", Value = "", Amount = 4000.50m, Currency = "CHF", IsWon = true, ClosedAtUtc = Now, CreatedAtUtc = Now };
            db.Deals.Add(deal);
            db.Leads.Single(l => l.Name == "Is a member now").ConvertedToDealId = deal.Id;

            void Call(string lead, string direction, string outcome) => db.Activities.Add(new Activity
            {
                Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, LeadId = Named(lead), Type = "call", Direction = direction, Outcome = outcome, OccurredAtUtc = Now, CreatedAtUtc = Now,
            });
        });

        Names(await LookAsync(team.Rep, "leads", new { notCalled = true })).Should().Equal(["Waits longest"], "they rang, nobody took it, and an e-mail is no call");

        // What was put down in another way than with the button leaves the clock running: these two still wait, and nobody may say that nobody has spoken to them.
        var waiting = await LookAsync(team.Rep, "leads", new { waitingOnly = true, take = 1 });
        (waiting.GetProperty("total").GetInt32(), waiting.GetProperty("neverContacted").GetInt32()).Should().Be((2, 0), "of all of them, and not only of the page");
        await team.App.ChangeAsync(db => db.Activities.RemoveRange(db.Activities.Where(a => a.Type == "email")));
        (await LookAsync(team.Rep, "leads", new { waitingOnly = true })).GetProperty("neverContacted").GetInt32().Should().Be(1, "that they rang and nobody took it is no word of ours");

        var sources = (await LookAsync(team.Rep, "leads", new { groupBy = "source", state = "all" })).GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("key").GetString()!, g => g.GetProperty("outcome").ToString());
        sources["Website"].Should().Be("""{"qualified":1,"converted":1,"won":1,"wonSum":{"CHF":4000.50}}""");
        sources["Referral"].Should().Be("""{"qualified":1,"converted":0,"won":0,"wonSum":{}}""");
        (await LookAsync(team.Rep, "leads", new { groupBy = "source" })).GetProperty("groups")[0].GetProperty("outcome").ValueKind.Should().Be(JsonValueKind.Null, "those who became customers are not in it");

        await team.App.ChangeAsync(db => db.Deals.Single().IsPrivate = true);
        foreach (var (who, outcome) in new[] { (team.Rep, """{"qualified":1,"converted":1,"won":0,"wonSum":{}}"""), (team.Owner, """{"qualified":1,"converted":1,"won":1,"wonSum":{"CHF":4000.50}}""") })
            (await LookAsync(who, "leads", new { groupBy = "source", state = "all", sources = new[] { "website" } })).GetProperty("groups")[0].GetProperty("outcome").ToString().Should().Be(outcome, "a private deal is for its own people to know");
    }

    [Fact]
    public async Task WhomNobodyPhonedYet_AndWhatBecameOfTheLeadsOfASource()
    {
        await using var team = await OpenAsync();
        await SourcesAsync(team);
    }

    [SqlServerFact]
    public Task WhomNobodyPhonedYet_AndWhatBecameOfTheLeadsOfASource_OnSqlServer() => OnSqlServerAsync(SourcesAsync);

    /// <summary>On both hosts: how our contract with a lead stands, by the contract itself or by the tracker, and that nobody who has it or was met is to be called for the first time.</summary>
    private static async Task ContractsAsync(ClubTeam team)
    {
        await team.App.ChangeAsync(db =>
        {
            foreach (var (name, order) in new[] { ("New", 1), ("Contacted", 2), ("Contract Pending", 3), ("Awaiting Signature", 4), ("Signed", 5), ("Lost / Not Interested", 6) })
                db.LeadStatuses.Add(new LeadStatus { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = name, DisplayOrder = order });
            var secret = new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Secret", IsPrivate = true, CreatedAtUtc = Now };
            db.Deals.Add(secret);
            // CadenceE writes the contract on the tracker, whose first steps nobody filled in.
            string onTracker(int day) => $$"""{"contractStatus":"yes","contractSentDate":"{{Day(day)}}","contractSigned":"pending"}""";

            Contract(Lead("Has it", "Awaiting Signature", onTracker(0)), ContractStatuses.Sent, -20, c => c.SentByUserId = team.RepId);
            Contract(Lead("Signed it", "Awaiting Signature", onTracker(-9)), ContractStatuses.SignedByClient, -9, c => c.ClientSignedAtUtc = Now.AddDays(-6));
            Contract(Lead("Both signed", "Signed", $$"""{"contractStatus":"yes","contractSentDate":"{{Day(-9)}}","contractSigned":"yes","signatureDate":"{{Day(-7)}}"}"""), ContractStatuses.Countersigned, -9, c => (c.ClientSignedAtUtc, c.CounterSignedAtUtc) = (Now.AddDays(-8), Now.AddDays(-7)));
            Contract(Lead("Was voided", "Awaiting Signature", onTracker(-30)), ContractStatuses.Voided, -30, c => c.UpdatedAtUtc = Now.AddDays(-28));
            Contract(Lead("On a private deal", "New", null), ContractStatuses.Sent, -9, c => c.DealId = secret.Id);
            Lead("Has it by the tracker", "New", onTracker(-12));
            Lead("Comes today", "Connected", $$"""{"outreachStatus":"contacted","contactOutcome":"meeting_scheduled","meetingDate":"{{Day(0)}}","contractStatus":"yes","contractSentDate":"{{Day(-3)}}","contractSigned":"pending"}""");
            Lead("Gets it", "Contract Pending", """{"outreachStatus":"contacted","contactOutcome":"meeting_scheduled","meetingDate":"2026-01-10","meetingAttended":true,"stillInterested":true,"contractStatus":"to_be_sent"}""");
            Talk(Lead("Was met", "Qualified", null), "meeting", -30, null);
            Talk(Lead("Not reached", "Contacted", null), "call", -25, "no_answer");
            Talk(Lead("Only an e-mail", "Contacted", null), "email", -26, null);

            Lead Lead(string name, string status, string? tracker) => db.Leads.Add(new Lead
            {
                Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Status = status, PipelineState = tracker, CreatedAtUtc = Now.AddDays(-60),
            }).Entity;
            void Contract(Lead lead, string status, int sent, Action<Contract> more)
            {
                var contract = new Contract { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead.Id, Title = "Membership", CounterpartyName = lead.Name, CounterpartyEmail = lead.Email, Body = "The whole text", Status = status, SentAtUtc = Now.AddDays(sent), CreatedByUserId = team.OwnerId, CreatedAtUtc = Now, UpdatedAtUtc = Now, SigningTokenHash = $"{Guid.NewGuid():N}" };
                more(contract);
                db.Contracts.Add(contract);
            }
            void Talk(Lead lead, string type, int day, string? outcome) => db.Activities.Add(new Activity
            {
                Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, LeadId = lead.Id, Type = type, Direction = type == "meeting" ? null : "outbound", Outcome = outcome, OccurredAtUtc = Now.AddDays(day), CreatedAtUtc = Now,
            });
        });

        const string firstCall = "Make the first call and log whether they answered.", nothing = "no call, meeting or e-mail written down";
        async Task<Dictionary<string, (string? Contract, string? NextStep, string? LastContact)>> Said(HttpClient by) =>
            (await LookAsync(by, "leads", new { })).GetProperty("items").EnumerateArray().ToDictionary(l => l.GetProperty("name").GetString()!, l => (l.GetProperty("contract").GetString(), l.GetProperty("nextStep").GetString(), l.GetProperty("lastContact").GetString()));
        var leads = await Said(team.Rep);
        leads["Has it"].Should().Be(($"has had our contract since {Day(-20)} (20 days) and has not signed", "Follow up on the signature. It is still pending.", $"{Day(-20)}, contract sent, René Rep"), "the tracker says today, and the contract knows better");
        leads["Signed it"].Should().Be(($"they signed on {Day(-6)}, waits for our signature", "Countersign the contract. They have signed it.", $"{Day(-9)}, contract sent, Olga Owner; they signed our contract on {Day(-6)}"));
        leads["Both signed"].Should().Be(($"signed by both, by us on {Day(-7)}", "Ask for the deposit.", $"{Day(-9)}, contract sent, Olga Owner; they signed our contract on {Day(-8)}"));
        leads["Was voided"].Should().Be(($"voided on {Day(-28)}", "Record the contract decision: send it, reject the profile, or mark them as no longer interested.", $"{Day(-30)}, contract sent, Olga Owner"), "the tracker still says that it is with them");
        leads["Has it by the tracker"].Should().Be(($"has had our contract since {Day(-12)} (12 days), by the tracker, and has not signed", "Follow up on the signature. It is still pending.", $"{Day(-12)}, contract sent (from the tracker)"));
        leads["Was met"].Should().Be((null, "Record what they said: meeting, follow-up, or not interested.", $"{Day(-30)}, meeting, Olga Owner"));
        leads["Not reached"].Should().Be((null, "Call again at a different time of day. The last attempt had no answer.", $"{Day(-25)}, call, nobody answered, Olga Owner"));
        leads["Only an e-mail"].Should().Be((null, firstCall, $"{Day(-26)}, e-mail, Olga Owner"), "an e-mail is no call");
        leads["On a private deal"].Should().Be((null, firstCall, nothing), "a contract is as hidden as its deal");
        (await Said(team.Owner))["On a private deal"].Contract.Should().Be($"has had our contract since {Day(-9)} (9 days) and has not signed");

        // Whom nobody has contacted: how many of each status, and first whoever is close to a contract.
        var alone = await LookAsync(team.Rep, "leads", new { quietSince = Day(-8) });
        Names(alone).Should().Equal("Signed it", "Has it", "Has it by the tracker", "Gets it", "Was voided", "Both signed", "On a private deal", "Was met", "Only an e-mail", "Not reached");
        alone.GetProperty("order").GetString().Should().StartWith("First whoever has signed and waits for our signature, then who has our contract");
        Groups(alone).Select(g => $"{g.Key} {g.Value}").Should().Equal(["New 2", "Contacted 2", "Contract Pending 1", "Qualified 1", "Awaiting Signature 3", "Signed 1"], "one that the workspace has no more stands beside the one that took its place");
        Names(await LookAsync(team.Rep, "leads", new { quietSince = Day(-15) })).Should().Equal(["Has it", "Gets it", "Was voided", "On a private deal", "Was met", "Only an e-mail", "Not reached"], "a contract that went out is a contact");
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "step" })).Keys.Should().Equal("Outreach", "Meeting", "Contract");

        // The same on the list of what to do next, and when the lead is opened.
        var steps = (await LookAsync(team.Rep, "work", new { what = "next_steps", who = "team" })).GetProperty("items").EnumerateArray().Select(l => $"{l.GetProperty("name")}: {l.GetProperty("step")}");
        steps.Should().Equal("Comes today: hold meeting", "Signed it: countersign", "Both signed: ask deposit", "Has it: chase signature", "Has it by the tracker: chase signature", "Gets it: send contract", "Was voided: decide contract", "On a private deal: start outreach", "Only an e-mail: start outreach", "Not reached: try again", "Was met: record outcome");

        await team.App.ChangeAsync(db => db.Leads.Single(l => l.Name == "Gets it").PipelineState = $$"""{"contractStatus":"yes","contractSentDate":"{{Day(3)}}","contractSigned":"pending"}""");
        (await Said(team.Rep))["Gets it"].Should().Be(($"the tracker says that our contract goes to them on {Day(3)}", "Follow up on the signature. It is still pending.", nothing), "a day that is still to come is no contact");
    }

    [Fact]
    public async Task ALeadSaysHowItsContractStands_AndWhoHasOneIsNotToBeCalledForTheFirstTime()
    {
        await using var team = await OpenAsync();
        await ContractsAsync(team);
    }

    [SqlServerFact]
    public Task ALeadSaysHowItsContractStands_AndWhoHasOneIsNotToBeCalledForTheFirstTime_OnSqlServer() => OnSqlServerAsync(ContractsAsync);

    /// <summary>On both hosts: what each asked for and what was last written about them, theirs apart from ours. "No call written down" stands beside the note that tells of the call.</summary>
    private static async Task WordsAsync(ClubTeam team)
    {
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            Lead Named(string name) => db.Leads.Single(l => l.Name == name);
            Named("Waits longest").Description = $"A table for ten every Friday. {new string('x', 300)}";
            Named("Said yes").LastContactedAt = null;
            Written("Said yes", "note", null, "Phone call", "He wants the contract by post.");
            Written("Waits too", "email", "inbound", "Re: Welcome", "Is the terrace open in winter?");

            void Written(string lead, string type, string? direction, string title, string text) => db.Activities.Add(new Activity
            {
                Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, LeadId = Named(lead).Id, Type = type, Direction = direction, Subject = title, Body = text, OccurredAtUtc = Now.AddDays(-1), CreatedAtUtc = Now,
            });
        });

        var leads = (await LookAsync(team.Rep, "leads", new { })).GetProperty("items").EnumerateArray().ToDictionary(l => l.GetProperty("name").GetString()!);
        string? Theirs(string lead, string what) => leads[lead].GetProperty("strangers") is { ValueKind: JsonValueKind.Object } theirs ? theirs.GetProperty(what).GetString() : null;
        Theirs("Waits longest", "message").Should().StartWith("A table for ten every Friday. xxx").And.HaveLength(160).And.EndWith("…");
        Theirs("Waits longest", "lastEntry").Should().BeNull();
        leads["Said yes"].GetProperty("lastEntry").GetString().Should().Be($"{Day(-1)}, note, René Rep: Phone call. He wants the contract by post.");
        leads["Said yes"].GetProperty("lastContact").GetString().Should().EndWith($"; last note on {Day(-1)}, René Rep: \"Phone call\", which may tell of a call or a visit");
        (leads["Waits too"].GetProperty("lastEntry").GetString(), Theirs("Waits too", "lastEntry")).Should().Be((null, $"{Day(-1)}, e-mail: Re: Welcome. Is the terrace open in winter?"));
        leads["Imported"].GetProperty("strangers").ValueKind.Should().Be(JsonValueKind.Null);

        // Where the question is whom nobody has spoken to, a note may tell of a call to one of them.
        await team.App.ChangeAsync(db => db.Activities.Add(new Activity
        {
            Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, LeadId = db.Leads.Single(l => l.Name == "Imported").Id, Type = "note", Subject = "Anruf", OccurredAtUtc = Now.AddDays(-2), CreatedAtUtc = Now,
        }));
        var alone = await LookAsync(team.Rep, "leads", new { sort = "last_contact" });
        (alone.GetProperty("neverContacted").GetInt32(), alone.GetProperty("note").GetString()).Should().Be((3, "Of the 3 without any contact written down, 1 has a note, which may tell of a call or a visit."));
    }

    [Fact]
    public async Task ALeadInTheListSaysWhatItAskedFor_AndWhatWasLastWrittenAboutIt()
    {
        await using var team = await OpenAsync();
        await WordsAsync(team);
    }

    [SqlServerFact]
    public Task ALeadInTheListSaysWhatItAskedFor_AndWhatWasLastWrittenAboutIt_OnSqlServer() => OnSqlServerAsync(WordsAsync);

    /// <summary>On both hosts: where a lead comes from, by itself or by its company, and what is said when nobody knows.</summary>
    private static async Task TownsAsync(ClubTeam team)
    {
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            db.Companies.Single().Location = "Vevey";
            db.Leads.Single(l => l.Name == "Waits longest").CompanyId = db.Companies.Single().Id;
            foreach (var lead in db.Leads.Where(l => l.City == "Zürich")) lead.City = null;
        });

        var fromVevey = await LookAsync(team.Rep, "leads", new { town = "vevey" });
        Names(fromVevey).Should().Equal(["Called twice"], "it is the place of its company, and the other one says itself that it is from Genève");
        var lead = fromVevey.GetProperty("items")[0];
        (lead.GetProperty("town").GetString(), lead.GetProperty("townIs").GetString()).Should().Be(("Vevey", "their company's"));
        fromVevey.GetProperty("note").GetString().Should().Be("Not in this list: 3 more of whom nobody wrote down the town or the company's.");
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "town" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["Genève"] = 1, ["Vevey"] = 1, ["No town"] = 3 });
        (await LookAsync(team.Rep, "leads", new { town = "No town" })).GetProperty("total").GetInt32().Should().Be(3);

        // Asked for by name, whoever may be the one is listed and not left out.
        var anywhere = await LookAsync(team.Rep, "leads", new { town = "Vevey", words = "waits too" });
        Names(anywhere).Should().Equal("Waits too");
        anywhere.GetProperty("note").GetString().Should().Be(
            "None with this name is known to be from there. Listed is one of whom nobody wrote down the town or the company's: it may be the one. 1 lead is from there, whatever the words.");

        // On the website each writes the town in their own language, and some with its number.
        Names(await LookAsync(team.Rep, "leads", new { town = "Genf" })).Should().Equal("Waits longest");
        await team.App.ChangeAsync(db => db.Leads.Single(l => l.Name == "Waits too").City = "1800 Vevey");
        var both = await LookAsync(team.Rep, "leads", new { town = "Vevey" });
        Names(both).Should().Equal("Called twice");
        both.GetProperty("note").GetString().Should().StartWith("Not in this list, because it may be another place: \"1800 Vevey\".");
        Names(await LookAsync(team.Rep, "leads", new { town = "1800" })).Should().Equal("Waits too");
        await team.App.ChangeAsync(db => db.Leads.Single(l => l.Name == "Waits too").City = null);

        var nowhere = await LookAsync(team.Rep, "leads", new { town = "Bern", sources = new[] { "Website" } });
        nowhere.GetProperty("total").GetInt32().Should().Be(0);
        nowhere.GetProperty("note").GetString().Should().Be("No lead, and no lead's company, is written down in \"Bern\". Towns that are: Genève, Vevey. Not in this list: 1 more of whom nobody wrote down the town or the company's.");
    }

    [Fact]
    public async Task ALeadIsFromWhereItsCompanyIs_AndWhereNobodyKnowsItSaysSo()
    {
        await using var team = await OpenAsync();
        await TownsAsync(team);
    }

    [SqlServerFact]
    public Task ALeadIsFromWhereItsCompanyIs_AndWhereNobodyKnowsItSaysSo_OnSqlServer() => OnSqlServerAsync(TownsAsync);

    [Fact]
    public async Task TheWordsAreAboutTheLead_AndNotWhoItIsGivenTo()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        (await LookAsync(team.Rep, "leads", new { words = "rené rep" })).GetProperty("total").GetInt32().Should().Be(0, "\"the leads called Rep\" are not all that René has");
        Names(await LookAsync(team.Rep, "leads", new { words = new[] { "imported", "importiert", "said yes" } })).Should().BeEquivalentTo(["Imported", "Said yes"], "of several wordings one is enough");
    }

    [Fact]
    public async Task AReasonThatTheOtherFiltersLeaveNobodyWithIsNoUnknownOne()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        var none = await LookAsync(team.Rep, "leads", new { lossReason = "fee", from = Day(-10) });
        none.GetProperty("total").GetInt32().Should().Be(0);
        none.GetProperty("note").GetString().Should().Be("Leads were lost for this reason, but none that the other filters leave.");
    }

    [Fact]
    public async Task WhatIsSpeltNearlyLikeTheWords_IsToldAndNotCounted()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        var near = await LookAsync(team.Rep, "leads", new { words = "kredit" });
        near.GetProperty("total").GetInt32().Should().Be(0);
        near.GetProperty("note").GetString().Should().StartWith("Not in this list, because they are only spelt nearly like it: \"crédit\" (1).");
        (await LookAsync(team.Rep, "leads", new { words = "kredit", state = "lost" })).GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null, "the one with that name is open");
        (await LookAsync(team.Rep, "leads", new { words = "credit longest" })).GetProperty("note").GetString().Should().Be("Nothing has all of these words. Alone: \"credit\" 1, \"longest\" 1.");
    }

    [Fact]
    public async Task ALeadSaysWhereItIs_AndWhatToDoNext()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org);

        var called = (await LookAsync(claude, "leads", new { words = "called twice" })).GetProperty("items")[0];
        called.GetProperty("nextStep").GetString().Should().Be("Book the meeting. They asked for a follow-up.");
        called.GetProperty("company").GetString().Should().Be("Crédit Alpin");
        called.GetProperty("owner").GetString().Should().Be("René Rep");
        called.GetProperty("lastContact").GetString().Should().Be($"{Day(-5)}, how is not known", "of a day that somebody typed in, nobody can say more");
        called.GetProperty("waitingDays").ValueKind.Should().Be(JsonValueKind.Null, "somebody answered it");

        var waits = (await LookAsync(claude, "leads", new { words = "waits longest" })).GetProperty("items")[0];
        waits.GetProperty("waitingDays").GetInt32().Should().Be(9);
        waits.GetProperty("nextStep").GetString().Should().StartWith("Make the first call");
        waits.GetProperty("lastContact").GetString().Should().Be("no call, meeting or e-mail written down");
        waits.GetProperty("phone").GetString().Should().Be("+41 22 555 01 01");
        var place = (await LookAsync(claude, "leads", new { words = "said yes" })).GetProperty("items")[0];
        (place.GetProperty("phone").GetString(), place.GetProperty("email").GetString()).Should().Be(("+41 79 555 03 03", "ueli@example.com"), "a place is reached through its contact person");

        var refused = (await LookAsync(claude, "leads", new { state = "lost", words = "turned down" })).GetProperty("items")[0];
        refused.GetProperty("step").GetString().Should().Be("Contract", "where it was lost");
        refused.GetProperty("lossReason").GetString().Should().Be("Two members were against it");
        refused.GetProperty("nextStep").ValueKind.Should().Be(JsonValueKind.Null);
        (await LookAsync(claude, "leads", new { state = "lost", words = "too expensive" })).GetProperty("items")[0]
            .GetProperty("status").GetString().Should().Be("Contacted", "the tracker says it is lost, whatever the status still says");
        (await LookAsync(claude, "leads", new { state = "lost", words = "by a click" })).GetProperty("items")[0]
            .GetProperty("nextStep").ValueKind.Should().Be(JsonValueKind.Null, "its tracker is empty, but nobody has to call somebody who is lost");
    }

    [Fact]
    public async Task WhoAskedNotToBeContactedIsMarked_HoweverTheClubKnowsThem()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            Lead Named(string name) => db.Leads.Single(l => l.Name == name);
            Stopped("Made from the lead", team.Org, c => c.ConvertedFromLeadId = Named("Called twice").Id);
            Stopped("With the same address", team.Org, c => c.Email = $" {Named("Imported").Email.ToUpperInvariant()}");
            Stopped("Of another workspace", Guid.NewGuid(), c => c.Email = Named("Said yes").Email);

            void Stopped(string name, Guid workspace, Action<Contact> how)
            {
                var contact = new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = workspace, Name = name, Email = "stopped@example.com", DoNotContact = true, CreatedAtUtc = Now };
                how(contact);
                db.Contacts.Add(contact);
            }
        });

        var claude = await team.App.ClaudeAsync(team.Rep, team.Org);
        Marked(await LookAsync(claude, "leads", new { })).Should().BeEquivalentTo("Called twice", "Imported");
        Marked(await LookAsync(claude, "work", new { what = "next_steps", who = "team" })).Should().BeEquivalentTo("Called twice", "Imported");

        static IEnumerable<string> Marked(JsonElement answer) =>
            answer.GetProperty("items").EnumerateArray().Where(l => l.GetProperty("doNotContact").GetBoolean()).Select(l => l.GetProperty("name").GetString()!);
    }

    /// <summary>A long list is read in another way than a short one.</summary>
    [Fact]
    public async Task TheSameIsSaidOfManyLeads_AsOfAFew()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db =>
        {
            foreach (var n in Enumerable.Range(1, 130))
            {
                var contact = new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = $"Person {n}", Email = $"person{n}@example.com", DoNotContact = n % 40 == 0, CreatedAtUtc = Now };
                var deal = new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = $"Deal {n}", ContactId = contact.Id, CreatedAtUtc = Now };
                var lead = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = contact.Name, Email = contact.Email, Status = "New", ConvertedToContactId = contact.Id, CreatedAtUtc = Now.AddDays(-200) };
                db.AddRange(contact, deal, lead);
                db.Activities.Add(new Activity
                {
                    Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Type = "call", LeadId = n % 3 == 0 ? lead.Id : null, ContactId = n % 3 == 1 ? contact.Id : null, DealId = n % 3 == 2 ? deal.Id : null,
                    OccurredAtUtc = Now.AddDays(-n), CreatedAtUtc = Now,
                });
            }
        });

        var hundred = await LookAsync(team.Rep, "leads", new { sort = "last_contact", take = 100 });
        hundred.GetProperty("note").GetString().Should().Be("What they asked for and what was last written about them is only on a page of 30 or fewer.");
        var many = Rows(hundred);
        many.Select(l => l.GetProperty("name").GetString()).Should().Equal(Enumerable.Range(31, 100).Reverse().Select(n => $"Person {n}"), "each was called a day after the one before");
        var few = Rows(await LookAsync(team.Rep, "leads", new { take = 30, ids = many.Take(30).Select(l => l.GetProperty("id").GetString()) })).ToDictionary(l => l.GetProperty("name").GetString()!);
        foreach (var lead in many.Take(30))
            lead.GetProperty("lastContact").GetString().Should().Be(few[lead.GetProperty("name").GetString()!].GetProperty("lastContact").GetString()).And.Contain("call");

        var calls = await LookAsync(team.Rep, "work", new { what = "next_steps", calls = true, who = "team", take = 3 });
        Names(calls).Should().Equal("Person 130", "Person 129", "Person 128");
        (calls.GetProperty("total").GetInt32(), calls.GetProperty("notListed").GetString()).Should().Be((127, "asked not to be contacted: Person 120, Person 40, Person 80"));

        static List<JsonElement> Rows(JsonElement answer) => answer.GetProperty("items").EnumerateArray().ToList();
    }

    [Theory]
    [InlineData("""{"statuses":["New","Hot"]}""", "There is no status \"Hot\". Choose one of: New, Contacted, Contract Pending, Lost / Not Interested, Signed.")]
    [InlineData("""{"sources":["Radio"]}""", "There is no source \"Radio\". Choose one of: Fair, ")]
    [InlineData("""{"steps":["Negotiation"]}""", "There is no step \"Negotiation\". Choose one of: Outreach, Meeting, Contract, Signature, Deposit, No step.")]
    [InlineData("""{"tag":"Tennis"}""", "There is no tag \"Tennis\". Choose one of: Golf, VIP.")]
    [InlineData("""{"lossReason":"weather"}""", "There is no reason \"weather\". Choose one of: ")]
    [InlineData("""{"state":"won"}""", "There is no state \"won\". Choose one of: open, lost, converted, all.")]
    public async Task AWordNobodyKnowsIsRefused_NotAnsweredWithNothing(string question, string words)
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        (await RefusedAsync(team.Rep, "leads", JsonDocument.Parse(question).RootElement)).Should().StartWith(words);
    }

    [Fact]
    public async Task ThePagesHoldEveryLeadOnce_EvenWhenAllCameInTheSameMoment()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db => db.Leads.AddRange(Enumerable.Range(1, 45).Select(n => new Lead
        {
            Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = $"Lead {n % 5}", Email = $"lead{n}@example.com", Status = "New", CreatedAtUtc = Now, LeadScore = n % 3,
        })));

        foreach (var sort in new[] { "newest", "oldest", "waiting_longest", "score", "name", "last_contact" })
        {
            var seen = new List<string>();
            for (var page = 1; page <= 4; page++)
                seen.AddRange((await LookAsync(team.Rep, "leads", new { sort, page, take = 15 })).GetProperty("items").EnumerateArray().Select(l => l.GetProperty("id").GetString()!));
            seen.Should().HaveCount(45, sort).And.OnlyHaveUniqueItems(sort);
        }
    }
}
