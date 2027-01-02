using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.FindWorld;

namespace ACI.WebApi.Tests;

/// <summary>
/// What the team did (POST /api/assistant/look/activity) and who changed what (…/look/changes):
/// each person what they may know of, counted right, on pages that neither skip nor repeat a row.
/// </summary>
public class AssistantHistoryTests
{
    private static int Total(JsonElement list) => list.GetProperty("total").GetInt32();

    private static List<string?> Texts(JsonElement list) => list.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("text").GetString()).ToList();

    private static string Day(int daysFromNow) =>
        TimeZoneInfo.ConvertTimeFromUtc(Now.AddDays(daysFromNow), TimeZoneInfo.FindSystemTimeZoneById("Europe/Zurich")).ToString("yyyy-MM-dd");

    /// <summary>Every row of a list, a page at a time, each page saying the same total.</summary>
    private static async Task<List<string>> EveryPageAsync(HttpClient client, string address, int take)
    {
        var rows = new List<string>();
        for (var page = 1; ; page++)
        {
            var answer = await AskAsync(client, address, new { take, page });
            rows.AddRange(answer.GetProperty("items").EnumerateArray().Select(i => i.GetRawText()));
            answer.GetProperty("page").GetInt32().Should().Be(page);
            if (answer.GetProperty("items").GetArrayLength() == 0)
            {
                rows.Should().HaveCount(Total(answer)).And.OnlyHaveUniqueItems();
                return rows;
            }
        }
    }

    // ── what the team did ──────────────────────────────────────────────────

    [Fact]
    public async Task TheTimelineIsEverybodysButForAPrivateDeal()
    {
        await using var world = await OpenAsync();

        var annas = await AskAsync(world.Anna.Client, "activity", new { });
        var bens = await AskAsync(world.Ben.Client, "activity", new { });

        Texts(annas).Should().Equal("meeting. Coffee, and a walk through the harbour.", "email. Please call me in the morning.", "call. Wants to visit in January.", "note. Asked about the boat dock.");
        Total(annas).Should().Be(4);
        Texts(bens).Should().Contain("note. The Regatta needs a sponsor.").And.HaveCount(5);
        Total(await AskAsync(world.Vera.Client, "activity", new { })).Should().Be(4);
        Total(await AskAsync(world.Olivia.Client, "activity", new { })).Should().Be(5);

        var reply = annas.GetProperty("items")[1];
        (reply.GetProperty("who").GetString(), reply.GetProperty("fromOutside").GetBoolean()).Should().Be((null, true), "Ben did not write what a customer answered him");
        reply.GetProperty("on").EnumerateArray().Select(o => (o.GetProperty("kind").GetString(), o.GetProperty("id").GetGuid(), o.GetProperty("name").GetString()))
            .Should().Equal(("lead", world.Ids["lead"], "Käthi Keller"));
        await RecordAsync(world.Anna.Client, reply.GetProperty("kind").GetString()!, reply.GetProperty("id").GetGuid());
        annas.GetProperty("items")[2].GetProperty("on").EnumerateArray().Select(o => (o.GetProperty("kind").GetString(), o.GetProperty("name").GetString()))
            .Should().Equal([("deal", "Company membership"), ("contact", "Käthi Keller")], "a deal's name does not say with whom the call was");
    }

    [Fact]
    public async Task AnEntryWithoutADirectionIsInBoth_AndSaysThatItIsNotKnown()
    {
        await using var world = await OpenAsync((w, db) => db.Activities.Add(new Activity
        {
            Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Type = "email", Subject = "Our visit", Body = "It was lovely.", LeadId = w.Ids["lead"], OccurredAtUtc = Now.AddDays(-1), CreatedAtUtc = Now,
        }));

        foreach (var (direction, entries) in new[] { ("inbound", new[] { "email: not known", "email: inbound", "call: not known" }), ("outbound", ["email: not known", "call: not known"]) })
        {
            var answer = await AskAsync(world.Ben.Client, "activity", new { direction });
            answer.GetProperty("items").EnumerateArray().Select(i => $"{i.GetProperty("what")}: {i.GetProperty("direction")}").Should().Equal(entries, direction);
            answer.GetProperty("directionNotKnown").GetInt32().Should().Be(2);
            answer.GetProperty("items")[0].GetProperty("who").GetString().Should().Be("Anna Meier", "she wrote it down");
        }
        (await AskAsync(world.Ben.Client, "activity", new { })).GetProperty("directionNotKnown").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task EachFilterNarrowsIt()
    {
        await using var world = await OpenAsync();
        async Task<string?[]> Asked(object question) => [.. Texts(await AskAsync(world.Anna.Client, "activity", question)).Select(t => t!.Split('.')[0])];

        (await Asked(new { who = world.Ben.Id })).Should().Equal(["meeting", "call", "note"], "the e-mail is a customer's answer to him");
        (await Asked(new { who = "me" })).Should().BeEmpty();
        (await Asked(new { who = world.Ben.Id, direction = "inbound" })).Should().Equal(["email", "call"], "of the call nobody said who rang whom");
        (await Asked(new { types = new[] { "call", "email" } })).Should().Equal("email", "call");
        (await Asked(new { from = Day(-6), to = Day(-3) })).Should().Equal(["email", "call"], "the last day counts whole");
        (await Asked(new { to = Day(-7) })).Should().Equal("note");
        (await Asked(new { record = new { kind = "deal", id = world.Ids["deal"] } })).Should().Equal("call");
        (await Asked(new { record = new { kind = "lead", id = world.Ids["lead"] } })).Should().Equal(["meeting", "email", "note"], "the note is on the contact the lead became");
        (await Asked(new { record = new { kind = "company", id = world.Ids["company"] } })).Should().Equal("meeting", "email", "call", "note");
        (await Asked(new { words = "boat docks" })).Should().Equal(["note"], "words mean here what they mean in the search");
        (await Asked(new { words = "Kaethi Keller", types = new[] { "note" } })).Should().Equal("note");
        (await Asked(new { words = "keller january" })).Should().Equal(["call"], "it is on the deal with her");
        (await Asked(new { words = "Käthi's call in January" })).Should().Equal(["call"], "little words are not looked for");
        (await Asked(new { words = "visit January 25" })).Should().BeEmpty("every word has to be there");
        (await Asked(new { words = Private })).Should().BeEmpty();
    }

    /// <summary>On both hosts: the same request in three languages, and each person once with how much there is of them.</summary>
    private static async Task PeopleAsync(FindWorld world)
    {
        await world.App.ChangeAsync(db =>
        {
            var other = new Lead { Id = Guid.NewGuid(), UserId = world.Anna.Id, OrganizationId = world.Club, Name = "Urs Aebi", Email = "urs@example.com", Status = "New", CreatedAtUtc = Now };
            db.Leads.Add(other);
            Note("Er fragt nach einem Bootssteg.", 9, a => a.LeadId = other.Id);
            Note("Un ponton pour son bateau.", 3, a => a.LeadId = other.Id);
            Note("Again about the boat dock.", 1, a => a.LeadId = world.Ids["lead"]);

            void Note(string text, int daysAgo, Action<Activity> on)
            {
                var note = new Activity { Id = Guid.NewGuid(), UserId = world.Ben.Id, OrganizationId = world.Club, Type = "note", Body = text, OccurredAtUtc = Now.AddDays(-daysAgo), CreatedAtUtc = Now };
                on(note);
                db.Activities.Add(note);
            }
        });
        var words = new[] { "boat dock", "Bootssteg", "ponton", "of the" };

        Texts(await AskAsync(world.Vera.Client, "activity", new { words })).Should().BeEquivalentTo(
            ["Again about the boat dock.", "Un ponton pour son bateau.", "note. Asked about the boat dock.", "Er fragt nach einem Bootssteg."], "of several wordings one is enough");
        Total(await AskAsync(world.Vera.Client, "activity", new { words = "boat dock" })).Should().Be(2);

        var people = await AskAsync(world.Vera.Client, "activity", new { words, perPerson = true });
        (Total(people), people.GetProperty("entries").GetInt32()).Should().Be((2, 4));
        people.GetProperty("items").EnumerateArray().Select(p => $"{p.GetProperty("on")[0].GetProperty("name")} {p.GetProperty("entries")}: {p.GetProperty("text")}")
            .Should().Equal(["Käthi Keller 2: Again about the boat dock.", "Urs Aebi 2: Un ponton pour son bateau."], "the older note is on the contact the lead became: that is one person");
        Texts(await AskAsync(world.Vera.Client, "activity", new { words, perPerson = true, take = 1, page = 2 })).Should().Equal("Un ponton pour son bateau.");
    }

    [Fact]
    public async Task WhoSpokeOfSomethingIsFoundInEveryLanguage_AndEachPersonOnce()
    {
        await using var world = await OpenAsync();
        await PeopleAsync(world);
    }

    [SqlServerFact]
    public Task WhoSpokeOfSomethingIsFoundInEveryLanguage_AndEachPersonOnce_OnSqlServer() => OnSqlServerAsync(PeopleAsync);

    [Fact]
    public async Task EntriesOfTheSameMinuteAreOnOnePageOnly()
    {
        await using var world = await OpenAsync((w, db) => db.Activities.AddRange(Enumerable.Range(1, 43).Select(i => new Activity
        {
            Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Type = "note", Body = $"Imported {i}", ContactId = w.Ids["contact"], OccurredAtUtc = Now.AddDays(-20), CreatedAtUtc = Now,
        })));

        (await EveryPageAsync(world.Anna.Client, "activity", 10)).Should().HaveCount(4 + 43);
    }

    [Fact]
    public async Task WhatADeletedPrivateDealLeavesBehindStaysWithItsAuthor()
    {
        await using var world = await OpenAsync((w, db) => db.Activities.Single(a => a.Id == w.Hidden["note"]).ContactId = null);
        (await world.Ben.Client.DeleteAsync($"/api/deals/{world.Hidden["deal"]}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        Texts(await AskAsync(world.Ben.Client, "activity", new { })).Should().Contain("note. The Regatta needs a sponsor.");
        (await AskAsync(world.Anna.Client, "activity", new { })).GetRawText().Should().NotContain(Private);
        await (await world.Anna.Client.GetAsync($"/api/assistant/look/record/note/{world.Hidden["note"]}")).ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task WithoutTheSalesModuleNoLeadAndNoDealIsNamed()
    {
        await using var world = await OpenAsync();
        await world.SwitchOffAsync("sales");

        var list = await AskAsync(world.Olivia.Client, "activity", new { });

        list.GetProperty("items").EnumerateArray().Where(i => i.GetProperty("on").ValueKind != JsonValueKind.Null).SelectMany(i => i.GetProperty("on").EnumerateArray())
            .Select(o => o.GetProperty("kind").GetString()).Distinct().Should().Equal("contact");
        // Asked for by the question itself, whether there is one or not.
        foreach (var (address, question) in new (string, object)[]
        {
            ("activity", new { record = new { kind = "lead", id = world.Ids["lead"] } }), ("activity", new { record = new { kind = "deal", id = Guid.NewGuid() } }),
            ("changes", new { record = new { kind = "deal", id = world.Hidden["deal"] } }), ("changes", new { of = "lead" }),
        })
            await (await world.Vera.Client.PostAsync($"/api/assistant/look/{address}", Workspaces.Body(question))).ShouldSayItIsOffAsync("sales", $"{address} {question}");
    }

    [Theory]
    [InlineData("""{"who":"7f0f2f0e-0000-4000-8000-000000000001"}""", HttpStatusCode.BadRequest, "unknown_choice", "Anna Meier")]
    [InlineData("""{"types":["note","fax"]}""", HttpStatusCode.BadRequest, "unknown_choice", "meeting")]
    [InlineData("""{"direction":"both"}""", HttpStatusCode.BadRequest, "unknown_choice", "inbound")]
    [InlineData("""{"record":{"kind":"space","id":"7f0f2f0e-0000-4000-8000-000000000001"}}""", HttpStatusCode.BadRequest, "unknown_choice", "company")]
    [InlineData("""{"record":{"kind":"deal","id":"7f0f2f0e-0000-4000-8000-000000000001"}}""", HttpStatusCode.NotFound, "not_found", "no such record")]
    [InlineData("""{"from":"last week"}""", HttpStatusCode.BadRequest, "invalid", "2026-11-02")]
    [InlineData("""{"from":"2026-11-02","to":"2026-10-02"}""", HttpStatusCode.BadRequest, "invalid", "ends before")]
    [InlineData("""{"types":["system"],"words":"boat"}""", HttpStatusCode.BadRequest, "invalid", "words")]
    public async Task AFilterThatNamesNothingIsRefused_NotPassedOver(string question, HttpStatusCode status, string errorType, string says)
    {
        await using var world = await OpenAsync();

        var res = await world.Anna.Client.PostAsync("/api/assistant/look/activity", new StringContent(question, System.Text.Encoding.UTF8, "application/json"));

        await res.ShouldBeRefusedAsync(status, errorType);
        (await res.Content.ReadAsStringAsync()).Should().Contain(says);
    }

    // ── who changed what ───────────────────────────────────────────────────

    [Fact]
    public async Task TheChangesAreThoseOfTheHistoryPage_LessWhatIsClosedToClaude()
    {
        await using var world = await OpenAsync();
        using var page = await ClaudeDoor.JsonAsync(await world.Olivia.Client.GetAsync("/api/audit?limit=500"));
        var kinds = new[] { "lead", "deal", "contact", "company", "task" };
        page.RootElement.EnumerateArray().Select(e => e.GetProperty("entityType").GetString()).Should().Contain(k => !kinds.Contains(k), "or this test shows nothing");

        var rows = await EveryPageAsync(world.Olivia.Client, "changes", 3);

        rows.Should().HaveCount(page.RootElement.EnumerateArray().Where(e => kinds.Contains(e.GetProperty("entityType").GetString()))
            .DistinctBy(e => (e.GetProperty("entityId").GetString(), e.GetProperty("actorName").GetString(), e.GetProperty("createdAtUtc").GetString()![..16])).Count() - 1, "the contact that came with the lead is told of with the lead");
    }

    /// <summary>On both hosts: what one person saved on one record in one minute is one line, whatever the app wrote down of it.</summary>
    private static async Task SavedAsync(FindWorld world)
    {
        var (lead, at) = (world.Ids["lead"], new DateTime(2026, 3, 2, 10, 15, 20, DateTimeKind.Utc));
        await world.App.ChangeAsync(db =>
        {
            Line(0, world.Ben.Id, "status_changed", "Status changed from New to Lost", """[{"field":"status","from":"New","to":"Lost"}]""");
            Line(0, world.Ben.Id, "updated", "Updated pipeline progress", """[{"field":"pipeline.meetingAttended","to":"true"}]""");
            Line(3, world.Ben.Id, "updated", "Updated pipeline progress", """[{"field":"pipeline.dropoutReason","to":"other"},{"field":"description","to":"They wrote it"}]""");
            Line(5, world.Anna.Id, "updated", "Updated details", null);
            Line(60, world.Ben.Id, "updated", "Updated details", null);

            void Line(int seconds, Guid who, string action, string summary, string? changes) => db.AuditEvents.Add(new AuditEvent
            {
                Id = Guid.NewGuid(), OrganizationId = world.Club, OwnerUserId = world.Anna.Id, EntityType = "lead", EntityId = lead, EntityLabel = "Käthi Keller", Action = action, Summary = summary, Changes = changes,
                ActorUserId = who, ActorName = who == world.Ben.Id ? "Ben" : "Anna", CreatedAtUtc = at.AddSeconds(seconds),
            });
        });
        var asked = new { record = new { kind = "lead", id = lead }, from = "2026-03-02", to = "2026-03-02" };

        var changes = await AskAsync(world.Vera.Client, "changes", asked);

        Total(changes).Should().Be(3);
        changes.GetProperty("items").EnumerateArray().Select(c => $"{c.GetProperty("who")}: {c.GetProperty("text")}").First().Should().Be("Ben: Updated details");
        var saved = changes.GetProperty("items").EnumerateArray().Single(c => c.GetProperty("fields").GetArrayLength() > 0);
        saved.GetProperty("text").GetString()!.Split("; ").Should().BeEquivalentTo("Status changed from New to Lost", "Updated pipeline progress");
        saved.GetProperty("fields").EnumerateArray().Select(f => $"{f.GetProperty("field")} {f.GetProperty("to")}").Should().BeEquivalentTo("status Lost", "Came to the meeting Yes", "Reason for dropping out Other Reason");
        (saved.GetProperty("when").GetDateTime(), saved.GetProperty("who").GetString()).Should().Be((at.AddSeconds(3), "Ben"));

        var pages = new List<string>();
        for (var page = 1; page <= 3; page++) pages.AddRange((await AskAsync(world.Vera.Client, "changes", new { asked.record, asked.from, asked.to, take = 1, page })).GetProperty("items").EnumerateArray().Select(c => c.GetRawText()));
        pages.Should().Equal(changes.GetProperty("items").EnumerateArray().Select(c => c.GetRawText()), "a page neither skips nor repeats one");
        Total(await AskAsync(world.Vera.Client, "changes", new { asked.record, asked.from, asked.to, words = new[] { "Lost", "verloren" } })).Should().Be(1);

        var once = await AskAsync(world.Vera.Client, "changes", new { asked.record, asked.from, asked.to, perPerson = true });
        (Total(once), once.GetProperty("entries").GetInt32(), once.GetProperty("items")[0].GetProperty("entries").GetInt32()).Should().Be((1, 3, 3));
        Texts(once).Should().Equal("Updated details");
    }

    [Fact]
    public async Task WhatWasSavedOnOneRecordInOneMinuteIsOneLine()
    {
        await using var world = await OpenAsync();
        await SavedAsync(world);
    }

    [SqlServerFact]
    public Task WhatWasSavedOnOneRecordInOneMinuteIsOneLine_OnSqlServer() => OnSqlServerAsync(SavedAsync);

    /// <summary>On both hosts: the app makes a contact with every new lead, and they are told of as one person.</summary>
    private static async Task NewLeadAsync(FindWorld world)
    {
        async Task<JsonElement> Asked(object question) => await AskAsync(world.Vera.Client, "changes", question);
        static IEnumerable<string> Lines(JsonElement list) => list.GetProperty("items").EnumerateArray().Select(c => $"{c.GetProperty("kind")}: {c.GetProperty("text")}");
        (await world.Ben.Client.PostAsync("/api/leads", Workspaces.Body(new { name = "Nora Novak", email = "nora@example.com", status = "New" }))).IsSuccessStatusCode.Should().BeTrue();
        var contact = Guid.Empty;
        await world.App.ChangeAsync(db => contact = db.Contacts.Single(c => c.Name == "Nora Novak").Id);

        Lines(await Asked(new { who = world.Ben.Id })).Should().Contain("lead: Lead created").And.NotContain("contact: Contact created");
        Lines(await Asked(new { words = "Novak" })).Should().Equal("lead: Lead created");
        Lines(await Asked(new { record = new { kind = "contact", id = contact } })).Should().Equal(["contact: Contact created"], "whoever asks for the contact itself is told");

        (await world.Ben.Client.PostAsync("/api/deals", Workspaces.Body(new { name = "Dinner Novak", value = "100", contactId = contact }))).IsSuccessStatusCode.Should().BeTrue();
        (await world.Ben.Client.PutAsync($"/api/contacts/{contact}", Workspaces.Body(new { name = "Nora Novak", email = "nora@example.com", jobTitle = "Owner" }))).IsSuccessStatusCode.Should().BeTrue();

        Lines(await Asked(new { words = "Novak" })).Should().Equal("contact: Updated job title", "deal: Deal created", "lead: Lead created");
        var once = await Asked(new { words = "Novak", perPerson = true });
        Lines(once).Should().Equal(["contact: Updated job title", "deal: Deal created"], "what moved on a deal is asked by itself");
        (Total(once), once.GetProperty("entries").GetInt32()).Should().Be((2, 3));
        once.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("entries").GetInt32()).Should().Equal(2, 1);
        Lines(await Asked(new { words = "Novak", perPerson = true, take = 1, page = 2 })).Should().Equal("deal: Deal created");

        Lines(await Asked(new { words = "Novak", of = "deal" })).Should().Equal("deal: Deal created");
        var contacts = Lines(await Asked(new { words = "Novak", of = "contact" })).ToList();
        contacts.Should().OnlyContain(l => l.StartsWith("contact: "));
        string.Join("; ", contacts).Should().Contain("Contact created", "asked for contacts, the one that came with a lead was made too").And.Contain("Updated job title");
        var everything = await Asked(new { of = "deal", take = 100 });
        (Total(everything), Lines(everything).All(l => l.StartsWith("deal: "))).Should().Be((Lines(await Asked(new { take = 100 })).Count(l => l.StartsWith("deal: ")), true));
    }

    [Fact]
    public async Task ANewLeadAndItsContactAreOnePerson()
    {
        await using var world = await OpenAsync();
        await NewLeadAsync(world);
    }

    [SqlServerFact]
    public Task ANewLeadAndItsContactAreOnePerson_OnSqlServer() => OnSqlServerAsync(NewLeadAsync);

    [Fact]
    public async Task AChangeSaysWhoAndWhatItWasBefore()
    {
        await using var world = await OpenAsync();
        var lead = await RecordAsync(world.Anna.Client, "lead", world.Ids["lead"]);
        (await world.Ben.Client.PutAsync($"/api/leads/{world.Ids["lead"]}", Workspaces.Body(new
        {
            name = "Käthi Keller", email = "kaethi@example.com", city = "Lausanne", description = "They wrote it, and it is on the lead, marked as theirs.", version = lead.GetProperty("version").GetGuid(),
        }))).IsSuccessStatusCode.Should().BeTrue();

        var changes = await AskAsync(world.Anna.Client, "changes", new { record = new { kind = "lead", id = world.Ids["lead"] }, who = world.Ben.Id });

        var change = changes.GetProperty("items").EnumerateArray().First();
        (change.GetProperty("who").GetString(), change.GetProperty("kind").GetString(), change.GetProperty("title").GetString()).Should().Be(("ben@example.com", "lead", "Käthi Keller"), "the history keeps the name they signed in with");
        change.GetProperty("fields").EnumerateArray().Select(f => (f.GetProperty("field").GetString(), f.GetProperty("from").GetString(), f.GetProperty("to").GetString()))
            .Should().Contain(("city", "Vevey", "Lausanne"));
        change.GetRawText().Should().NotContain("They wrote it");
        Total(await AskAsync(world.Anna.Client, "changes", new { record = new { kind = "lead", id = world.Ids["lead"] }, who = world.Vera.Id })).Should().Be(0);
        Total(await AskAsync(world.Anna.Client, "changes", new { from = Day(1) })).Should().Be(0);
    }

    [Fact]
    public async Task ChangesAreFoundByWhoTheyAreAbout_AlsoWhenTheRecordIsGone()
    {
        await using var world = await OpenAsync((w, db) => db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = "Zara Dupont", Email = "zara@example.com", Status = "New", CreatedAtUtc = Now }));
        async Task<IEnumerable<string>> Asked(object question, HttpClient? by = null) =>
            (await AskAsync(by ?? world.Anna.Client, "changes", question)).GetProperty("items").EnumerateArray().Select(c => $"{c.GetProperty("kind")} {c.GetProperty("title")}").Distinct();

        (await Asked(new { words = "dupont" })).Should().Equal("lead Zara Dupont");
        (await Asked(new { words = "Kaethi Keller" })).Should().BeEquivalentTo(["lead Käthi Keller", "deal Company membership", "task Send the offer"], "what is hers has not always her name");
        (await Asked(new { words = "dupont vevey" })).Should().BeEmpty();
        (await Asked(new { words = "berth" })).Should().BeEmpty("she wrote it, and it does not name her");
        (await Asked(new { words = Private })).Should().BeEmpty();
        (await Asked(new { words = Private }, world.Ben.Client)).Should().Contain($"deal {Private} of the year");

        await world.App.ChangeAsync(db => db.Leads.Remove(db.Leads.Single(l => l.Name == "Zara Dupont")));
        (await Asked(new { words = "Dupont" })).Should().Equal("lead Zara Dupont");
        var res = await world.Anna.Client.PostAsync("/api/assistant/look/changes", Workspaces.Body(new { words = new string('a', 101) }));
        await res.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
    }

    [Fact]
    public async Task ChangesOfAKindThatIsNotThereAreRefused_AndCallsAndNotesHaveTypes()
    {
        await using var world = await OpenAsync();
        async Task<HttpResponseMessage> Asked(string address, object question) => await world.Anna.Client.PostAsync($"/api/assistant/look/{address}", Workspaces.Body(question));

        var member = await Asked("changes", new { of = "member" });
        await member.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "unknown_choice");
        (await member.Content.ReadAsStringAsync()).Should().Contain("lead, deal, contact, company, task");
        await (await Asked("activity", new { of = "deal" })).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
    }

    [Fact]
    public async Task APrivateDealHasNoHistoryForOthers_NotEvenByItsTasksOrOnceItIsDeleted()
    {
        await using var world = await OpenAsync();
        async Task SeenByItsPeopleOnlyAsync()
        {
            foreach (var client in new[] { world.Ben.Client, world.Olivia.Client })
                Named(await AskAsync(client, "changes", new { take = 100 })).Should().Contain([("deal", world.Hidden["deal"]), ("task", world.Hidden["task"])]);
            foreach (var client in new[] { world.Anna.Client, world.Vera.Client })
            {
                (await AskAsync(client, "changes", new { take = 100 })).GetRawText().Should().NotContain(Private);
                foreach (var kind in new[] { "deal", "task" })
                    await (await client.PostAsync("/api/assistant/look/changes", Workspaces.Body(new { record = new { kind, id = world.Hidden[kind] } })))
                        .ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found", kind);
            }
        }

        await SeenByItsPeopleOnlyAsync();
        (await world.Ben.Client.DeleteAsync($"/api/tasks/{world.Hidden["task"]}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await world.Ben.Client.DeleteAsync($"/api/deals/{world.Hidden["deal"]}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await SeenByItsPeopleOnlyAsync();
    }
}
