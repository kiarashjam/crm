using System.Net;
using System.Text.Json;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Services.Assistant;
using ACI.WebApi.Tests.Helpers;
using Assistant.Search;
using Microsoft.Extensions.Caching.Memory;
using static ACI.WebApi.Tests.Helpers.FindWorld;

namespace ACI.WebApi.Tests;

/// <summary>
/// The search over a workspace (POST /api/assistant/look/search): each person finds what they see
/// in the app, as it was last saved. How it matches words is in SearchTests.
/// </summary>
/// <remarks>The workspace is read once and kept for everybody, so each test lets somebody who sees more search first.</remarks>
public class AssistantSearchTests
{
    private static Task<JsonElement> SearchAsync(HttpClient client, string words, params string[] kinds) =>
        AskAsync(client, "search", new { words = new[] { words }, kinds });

    private static List<(string? Kind, Guid Id)> Found(JsonElement answer) => Named(answer, "found");

    private static Dictionary<string, int> Counts(JsonElement answer) =>
        answer.GetProperty("counts").EnumerateObject().ToDictionary(c => c.Name, c => c.Value.GetInt32());

    private static List<string?> Looked(JsonElement answer) => answer.GetProperty("looked").EnumerateArray().Select(k => k.GetString()).ToList();

    [Fact]
    public async Task EveryKindIsFoundByWhatOneSays_AndOpens()
    {
        await using var world = await OpenAsync();
        await world.Olivia.Client.LetClaudeInAsync(world.Club);
        var claude = await world.App.ClaudeAsync(world.Vera.Client, world.Club);
        var said = new Dictionary<string, string>
        {
            ["colleague"] = "Anna Maier", ["member"] = "Bruno Aebi", ["applicant"] = "Teo Bauman", ["lead"] = "Kaethi Keller", ["contact"] = "kaethi@example.com", ["company"] = "Garage Perret",
            ["deal"] = "company membership", ["contract"] = "the membership agreement", ["event"] = "summer concert", ["private_event"] = "wedding Perret", ["booking"] = "Aebi in the Salon Bleu",
            ["space"] = "salon bleu", ["meeting"] = "a walk through the harbour", ["task"] = "send the offer", ["note"] = "boat dock", ["call"] = "visit in January", ["email"] = "call me in the morning",
        };
        said.Keys.Should().BeEquivalentTo(LookKinds.All);

        foreach (var (kind, words) in said)
        {
            var answer = await SearchAsync(claude, words, kind);

            Found(answer).Should().StartWith([(kind, world.Ids[kind])], words);
            answer.GetProperty("found")[0].GetProperty("fit").GetString().Should().NotBe("weak", words);
            Looked(answer).Should().Equal(kind);
            var record = await RecordAsync(claude, kind, world.Ids[kind]);
            record.GetProperty("title").GetString().Should().NotBeNullOrEmpty();
        }
    }

    [Fact]
    public async Task ALeadAndTheContactItBecameAreOneRow_ButTheContactIsThereWithoutTheSalesModule()
    {
        await using var world = await OpenAsync();

        var keller = await SearchAsync(world.Anna.Client, "Käthi Keller");
        await world.SwitchOffAsync("sales");
        var withoutSales = await SearchAsync(world.Anna.Client, "Käthi Keller");

        Found(keller)[0].Should().Be(("lead", world.Ids["lead"]));
        Counts(keller).Should().NotContainKey("contact").And.Contain("lead", 1);
        Found(withoutSales)[0].Should().Be(("contact", world.Ids["contact"]));
        Counts(withoutSales).Should().BeEquivalentTo(new Dictionary<string, int> { ["contact"] = 1, ["note"] = 1 }, "what is on a lead or a deal is no longer said to be");
    }

    [Fact]
    public async Task APrivateDealIsNotFound_NotCounted_AndNotHintedAt()
    {
        await using var world = await OpenAsync();

        foreach (var client in new[] { world.Ben.Client, world.Olivia.Client })
            Found(await SearchAsync(client, Private)).Should().BeEquivalentTo(world.Hidden.Select(h => (h.Key, h.Value)));
        foreach (var client in new[] { world.Anna.Client, world.Vera.Client })
        {
            var answer = await SearchAsync(client, Private);
            Found(answer).Should().BeEmpty();
            Counts(answer).Should().BeEmpty();
            answer.GetProperty("words").GetProperty("regatta").GetInt32().Should().Be(0);
        }

        // Shown to everybody, hidden again, deleted: each time for the next question.
        await world.App.ChangeAsync(db => db.Deals.Single(d => d.Id == world.Hidden["deal"]).IsPrivate = false);
        Counts(await SearchAsync(world.Anna.Client, Private)).Should().Contain("deal", 1);
        await world.App.ChangeAsync(db => db.Deals.Single(d => d.Id == world.Hidden["deal"]).IsPrivate = true);
        Counts(await SearchAsync(world.Anna.Client, Private)).Should().BeEmpty();
        (await world.Ben.Client.DeleteAsync($"/api/deals/{world.Hidden["deal"]}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        Counts(await SearchAsync(world.Ben.Client, Private)).Should().NotContainKey("deal");
    }

    [Fact]
    public async Task WhatIsClosedToClaudeCannotBeSearchedEither()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            db.ClubMembers.Single(m => m.Id == w.Ids["member"]).Email = "bruno@example.com"; // which finds him, see below
            var tag = new Tag { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, Name = "Wackelkandidat", CreatedAtUtc = Now };
            db.Tags.Add(tag);
            db.RecordTags.Add(new RecordTag { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, TagId = tag.Id, EntityType = "member", RecordId = w.Ids["member"] });
            var field = new CustomFieldDefinition { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, EntityType = "member", Key = "allergies", Label = "Allergies", Type = "text" };
            db.CustomFieldDefinitions.Add(field);
            db.CustomFieldEntries.Add(new CustomFieldEntry { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, EntityType = "member", RecordId = w.Ids["member"], FieldId = field.Id, TextValue = "Haselnuss", TextKey = "Haselnuss" });
        });

        foreach (var words in new[] { "stays in the app", "Wackelkandidat", "Haselnuss" })
            Counts(await SearchAsync(world.Olivia.Client, words)).Should().BeEmpty(words);
    }

    [Fact]
    public async Task AMemberIsFoundByTheirEmailAndPhone_WhichAreNotShown()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            var bruno = db.ClubMembers.Single(m => m.Id == w.Ids["member"]);
            (bruno.Email, bruno.Phone) = ("b.aebi@harbour.example", "+41 79 555 12 34");
        });

        foreach (var words in new[] { "b.aebi@harbour.example", "079 555 12 34" })
        {
            var answer = await SearchAsync(world.Vera.Client, words, "member");
            Found(answer).Should().Equal([("member", world.Ids["member"])], words);
            answer.GetRawText().Should().NotContain("harbour").And.NotContain("555 12");
        }
    }

    [Fact]
    public async Task AColleagueIsFoundByTheirWholeAddress_WhichIsNotShown_AndNotByTheEndThatEverybodysHas()
    {
        await using var world = await OpenAsync((w, db) => db.Users.Single(u => u.Id == w.Ben.Id).Email = "bf@example.com");

        var answer = await SearchAsync(world.Vera.Client, "BF@Example.com");
        Found(answer).Should().Equal([("colleague", world.Ben.Id)]);
        answer.GetProperty("found")[0].GetProperty("fit").GetString().Should().Be("exact");
        answer.GetRawText().ToLowerInvariant().Should().NotContain("bf@").And.NotContain("example");

        // Every address of the team ends alike, often with the name of the company: whoever says that does not mean the team.
        foreach (var words in new[] { "example", "bf", "Example com", "hello@example.com", "quentin@example.com" })
            Found(await SearchAsync(world.Vera.Client, words, "colleague")).Should().BeEmpty(words);
        Found(await AskAsync(world.Vera.Client, "search", new { words = new[] { "Example", "bf@example.com" }, kinds = new[] { "colleague" } })).Should().Equal([("colleague", world.Ben.Id)]);
    }

    [Fact]
    public async Task AMemberWhoWasErasedIsNotFound()
    {
        await using var world = await OpenAsync((w, db) => db.ClubMembers.Single(m => m.Id == w.Ids["member"]).ErasedAtUtc = Now);

        Counts(await SearchAsync(world.Vera.Client, "Bruno Aebi", "member")).Should().BeEmpty();
    }

    [Fact]
    public async Task AGuestOfAnEventIsFoundAsTheEvent_WithHowTheyStand_AndAMemberAsThemselves()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            foreach (var (name, member) in new[] { ("Tilda Nyffeler", (Guid?)null), ("Bruno Aebi", w.Ids["member"]) })
                db.ClubPrivateEventGuests.Add(new ClubPrivateEventGuest { Id = Guid.NewGuid(), OrganizationId = w.Club, PrivateEventId = w.Ids["private_event"], Name = name, MemberId = member, Email = $"{Secret}@example.com", Notes = Secret, AddedAtUtc = Now });
            db.ClubEventRegistrations.Single(r => r.Status == RegistrationStatuses.Waitlisted).Name = "Alma Moretti";
            db.ClubEventRegistrations.Single(r => r.Status == RegistrationStatuses.Cancelled).Name = "Leo Morandi";
        });
        async Task<string> FirstAsync(string words)
        {
            var hit = (await SearchAsync(world.Vera.Client, words)).GetProperty("found")[0];
            return $"{hit.GetProperty("kind")}, {hit.GetProperty("fit")}, {hit.GetProperty("quote")}";
        }

        (await FirstAsync("Alma Moretti")).Should().Be("event, exact, on the waiting list: Alma Moretti");
        (await FirstAsync("Alma Moreti")).Should().Be("event, close, on the waiting list: Alma Moretti");
        (await FirstAsync("Tilda Nyffeler")).Should().Be("private_event, exact, on the guest list: Tilda Nyffeler");
        Counts(await SearchAsync(world.Vera.Client, "Leo Morandi", "event")).Should().BeEmpty("they are off the list");
        Counts(await SearchAsync(world.Vera.Client, "Bruno Aebi", "event", "private_event")).Should().BeEmpty("a member is found as the member, whose record names the events");
    }

    [Fact]
    public async Task AMemberIsFoundWithWhenTheyWereHere_WhatTheyComeForNext_AndARenewalThatIsNear()
    {
        await using var world = await OpenAsync();
        async Task<string?> DetailAsync() => (await SearchAsync(world.Vera.Client, "Bruno Aebi", "member")).GetProperty("found")[0].GetProperty("detail").GetString();
        static string On(double days) => TimeZoneInfo.ConvertTimeFromUtc(Now.AddDays(days), LookWorld.Zurich).ToString("yyyy-MM-dd HH:mm");

        const string reach = "phone and e-mail stand on their page";
        (await DetailAsync()).Should().Be($"Gold, Active, last here {On(-4)[..10]}, next: Salon Bleu {On(5)} and Summer concert {On(12)}, {reach}");

        await world.App.ChangeAsync(db =>
        {
            db.ClubMembers.Single(m => m.Id == world.Ids["member"]).RenewsAtUtc = Workspaces.WorkspaceToday.AddDays(12);
            db.ClubReservations.Single(b => b.Id == world.Ids["booking"]).Status = ReservationStatuses.Pending;
            var carols = new ClubEvent { Id = Guid.NewGuid(), OrganizationId = world.Club, Name = "Carols", Status = ClubEventStatuses.Completed, StartAtUtc = Now.AddDays(-2), EndAtUtc = Now.AddDays(-2).AddHours(1), CreatedAtUtc = Now, UpdatedAtUtc = Now };
            db.ClubEvents.Add(carols);
            db.ClubEventRegistrations.Add(new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = world.Club, EventId = carols.Id, MemberId = world.Ids["member"], Name = "Bruno Aebi", Status = RegistrationStatuses.CheckedIn, RegisteredAtUtc = Now });
        });
        (await DetailAsync()).Should().Be($"Gold, Active, last here for Carols (event), {On(-2)[..10]}, next: Salon Bleu {On(5)} (not confirmed) and Summer concert {On(12)}, renews: {Workspaces.WorkspaceToday.AddDays(12):yyyy-MM-dd}, in 12 days, {reach}");

        // Said once, of the one who fits best.
        await world.App.ChangeAsync(db => db.ClubMembers.Add(new ClubMember
        {
            Id = Guid.NewGuid(), OrganizationId = world.Club, OwnerUserId = world.Anna.Id, FirstName = "Bruna", LastName = "Aebi", Email = "", Tier = "Gold", Status = "Active", JoinedAtUtc = Now.AddYears(-1), RenewsAtUtc = Now.AddDays(200),
        }));
        async Task<List<string>> BothAsync(string words) => (await SearchAsync(world.Vera.Client, words, "member")).GetProperty("found").EnumerateArray().Select(h => $"{h.GetProperty("title")}: {h.GetProperty("detail")}").ToList();
        (await BothAsync("Bruna Aebi")).Should().HaveCount(2).And.HaveElementAt(0, "Bruna Aebi: Gold, Active, never checked in, neither a phone number nor an e-mail is entered").And.OnlyContain(h => h.StartsWith("Bruna") || !h.Contains("page"));
    }

    [Theory]
    [InlineData(MeetingBookingStatuses.Booked)]
    [InlineData(MeetingBookingStatuses.Declined)]
    [InlineData(MeetingBookingStatuses.Cancelled)]
    public async Task ARequestThatWasAnswered_IsNotFoundAsOneThatWaits(string status)
    {
        await using var world = await OpenAsync();
        Task<JsonElement> WaitsAsync() => SearchAsync(world.Anna.Client, "waits for an answer", "meeting");
        // As the website's report was written until the text was put right with the answer.
        await world.App.ChangeAsync(db => db.Activities.Single(a => a.Id == world.Ids["meeting"]).Body = "Requested on the website. It waits for an answer: approve or decline it on the lead.\nA walk through the harbour.");
        Found(await WaitsAsync()).Should().Equal(("meeting", world.Ids["meeting"]));

        await world.App.ChangeAsync(db => db.MeetingBookings.Single(m => m.Id == world.Ids["meeting"]).Status = status);

        Found(await WaitsAsync()).Should().BeEmpty();
        Found(await SearchAsync(world.Anna.Client, "a walk through the harbour", "meeting")).Should().Equal(("meeting", world.Ids["meeting"]));
    }

    [Fact]
    public async Task WhatWasJustSavedIsFoundByItsNewName()
    {
        await using var world = await OpenAsync();
        var changes = new (string Kind, string Word, Action<AppDbContext, Guid, string> Change)[]
        {
            ("company", "Zebulon", (db, id, word) => db.Companies.Single(c => c.Id == id).Name = word),
            ("contact", "Quartermain", (db, id, word) => db.Contacts.Single(c => c.Id == id).Name = word),
            ("lead", "Yellowstone", (db, id, word) => db.Leads.Single(l => l.Id == id).Name = word),
            ("deal", "Wolframite", (db, id, word) => db.Deals.Single(d => d.Id == id).Name = word),
            ("note", "Xylophone", (db, id, word) => db.Activities.Single(a => a.Id == id).Body = word),
            ("task", "Umbrella", (db, id, word) => db.TaskItems.Single(t => t.Id == id).Title = word),
            ("contract", "Kilimanjaro", (db, id, word) => db.Contracts.Single(c => c.Id == id).Title = word),
            ("member", "Thistlewood", (db, id, word) => db.ClubMembers.Single(m => m.Id == id).LastName = word),
            ("applicant", "Nightingale", (db, id, word) => db.ClubApplications.Single(a => a.Id == id).LastName = word),
            ("event", "Polonaise", (db, id, word) => db.ClubEvents.Single(e => e.Id == id).Name = word),
            ("private_event", "Obelisk", (db, id, word) => db.ClubPrivateEvents.Single(e => e.Id == id).Title = word),
            // A guest is found as the event, also one who was put on the list a moment ago.
            ("event", "Quillfeather", (db, id, word) => db.ClubEventRegistrations.Add(new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = db.ClubEvents.Single(e => e.Id == id).OrganizationId, EventId = id, Name = word, Status = RegistrationStatuses.Reserved, RegisteredAtUtc = Now })),
            ("private_event", "Jabberwock", (db, id, word) => db.ClubPrivateEventGuests.Add(new ClubPrivateEventGuest { Id = Guid.NewGuid(), OrganizationId = db.ClubPrivateEvents.Single(e => e.Id == id).OrganizationId, PrivateEventId = id, Name = word, AddedAtUtc = Now })),
            ("booking", "Vermicelli", (db, id, word) => db.ClubReservations.Single(b => b.Id == id).MemberName = word),
            ("space", "Marzipan", (db, id, word) => db.ClubResources.Single(s => s.Id == id).Name = word),
            // And the words that hang on a record: a tag, one of the workspace's own fields.
            ("lead", "Flamingo", (db, _, word) => db.Tags.Single().Name = word),
            ("member", "Rhubarb", (db, id, word) => db.CustomFieldEntries.Single(e => e.RecordId == id && e.TextValue == "Wine").TextValue = word),
        };

        foreach (var (kind, word, change) in changes)
        {
            Found(await SearchAsync(world.Anna.Client, word, kind)).Should().BeEmpty(word);
            await world.App.ChangeAsync(db => change(db, world.Ids[kind], word));
            Found(await SearchAsync(world.Anna.Client, word, kind)).Should().Equal([(kind, world.Ids[kind])], word);
        }

        // As the pages save: a new record, and one that is gone.
        (await world.Ben.Client.PostAsync("/api/leads", Workspaces.Body(new { name = "Xantippe Blum", email = "blum@example.com", status = "New" }))).StatusCode.Should().Be(HttpStatusCode.OK);
        Found(await SearchAsync(world.Anna.Client, "Xantippe Blum", "lead")).Should().ContainSingle();
        (await world.Anna.Client.DeleteAsync($"/api/tasks/{world.Ids["task"]}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        Found(await SearchAsync(world.Anna.Client, "Umbrella", "task")).Should().BeEmpty();
    }

    [Fact]
    public async Task WhatWasReadWhileSomebodySavedIsNotKept()
    {
        var memory = new SearchMemory(new MemoryCache(new MemoryCacheOptions()));
        var (club, read) = (Guid.NewGuid(), 0);
        Task<SearchCopy> AskAsync(bool saved = false) => memory.GetAsync(club, true, () =>
        {
            read++;
            if (saved) memory.Forget(club);
            return Task.FromResult(new SearchCopy(new SearchIndex([]), new(() => new SearchIndex([])), new HashSet<string>(), new Dictionary<string, string>()));
        }, default);

        await AskAsync(saved: true);
        await AskAsync();
        await AskAsync();

        read.Should().Be(2, "the first copy may miss what was saved, and the second is good for the third question too");
    }

    [Theory]
    [InlineData("sales", "member", "Bruno Aebi", "lead", "Käthi Keller", "lead deal contract")]
    [InlineData("club", "lead", "Käthi Keller", "member", "Bruno Aebi", "member applicant event private_event booking space")]
    public async Task AModuleThatIsSwitchedOffIsNotSearchedFromThenOn(string module, string still, string stillWords, string gone, string goneWords, string kinds)
    {
        await using var world = await OpenAsync();
        Found(await SearchAsync(world.Olivia.Client, goneWords, gone)).Should().NotBeEmpty();

        await world.SwitchOffAsync(module);

        var answer = await SearchAsync(world.Olivia.Client, goneWords);
        Counts(answer).Keys.Should().NotIntersectWith(kinds.Split(' '));
        Looked(answer).Should().Equal(LookKinds.All.Except(kinds.Split(' ')));
        Looked(await SearchAsync(world.Olivia.Client, goneWords, gone)).Should().BeEmpty("so it is not taken for \"there is none\"");
        Found(await SearchAsync(world.Olivia.Client, stillWords, still)).Should().NotBeEmpty();
    }

    [Fact]
    public async Task AnotherWorkspaceFindsNothingOfThisOne_AndSomebodyWhoWasRemovedNothingAtAll()
    {
        await using var world = await OpenAsync();
        await world.Olivia.Client.LetClaudeInAsync(world.Club);
        var claude = await world.App.ClaudeAsync(world.Anna.Client, world.Club);
        var (stranger, strangerId) = await Workspaces.SignInAsync(world.App, "eve@example.com");
        stranger.In(await Workspaces.CreateAsync(world.App, strangerId, "Hill Club"));
        await world.App.ChangeAsync(db => db.Users.Single(u => u.Id == strangerId).Name = "Eve Stone");
        foreach (var client in new[] { world.Anna.Client, claude })
            Found(await SearchAsync(client, "Keller")).Should().NotBeEmpty();

        Counts(await SearchAsync(stranger, "Keller")).Should().BeEmpty();
        Found(await SearchAsync(stranger, "Eve Stone")).Should().Equal(("colleague", strangerId));
        Counts(await SearchAsync(world.Olivia.Client, "Eve Stone")).Should().BeEmpty();

        await world.App.ChangeAsync(db => db.OrganizationMembers.Remove(db.OrganizationMembers.Single(m => m.UserId == world.Anna.Id)));
        foreach (var client in new[] { world.Anna.Client, claude })
            (await client.PostAsync("/api/assistant/look/search", Workspaces.Body(new { words = new[] { "Keller" } }))).IsSuccessStatusCode.Should().BeFalse();
        Found(await SearchAsync(world.Olivia.Client, "Anna Meier", "colleague")).Should().BeEmpty();
    }

    [Fact]
    public async Task ItGivesAsManyAsAsked_AndCountsThemAll()
    {
        await using var world = await OpenAsync((w, db) =>
            db.Leads.AddRange(Enumerable.Range(1, 30).Select(i => new Lead { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = $"Lionel Berger {i}", Email = $"l{i}@example.com", Status = "New", CreatedAtUtc = Now })));

        async Task<(int Found, int Counted)> Lionels(object question)
        {
            var answer = await AskAsync(world.Anna.Client, "search", question);
            return (Found(answer).Distinct().Count(), Counts(answer)["lead"]);
        }

        (await Lionels(new { words = new[] { "Lionel" } })).Should().Be((10, 30));
        (await Lionels(new { words = new[] { "Lionel" }, take = 25 })).Should().Be((25, 30));
        (await Lionels(new { words = new[] { "Zorro", "Lionel" }, take = 100 })).Should().Be((30, 30));
    }

    [Theory]
    [InlineData("""{"words":["Keller"],"kinds":["lead","invoice"]}""", "unknown_choice", "private_event")]
    [InlineData("""{"words":[]}""", "invalid", "words")]
    [InlineData("""{"kinds":["lead"]}""", "invalid", "words")]
    [InlineData("""{"words":["  "]}""", "invalid", "words")]
    [InlineData("""{"words":["a","b","c","d","e","f","g"]}""", "invalid", "6 ways")]
    public async Task AQuestionThatCannotBeAnsweredSaysWhy(string question, string errorType, string says)
    {
        await using var world = await OpenAsync();

        var res = await world.Anna.Client.PostAsync("/api/assistant/look/search", new StringContent(question, System.Text.Encoding.UTF8, "application/json"));

        await res.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, errorType);
        (await res.Content.ReadAsStringAsync()).Should().Contain(says);
    }

    [Fact]
    public async Task AKindOfOurOtherSystemsIsNotRefused_AndAFieldThatIsNoneIs()
    {
        await using var world = await OpenAsync();

        Looked(await SearchAsync(world.Anna.Client, "Keller", "payment", "lead")).Should().Equal("lead");
        (await world.Anna.Client.PostAsync("/api/assistant/look/search", Workspaces.Body(new { words = new[] { "Keller" }, status = "Hot" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
