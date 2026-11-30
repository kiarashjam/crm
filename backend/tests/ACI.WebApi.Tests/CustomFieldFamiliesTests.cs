using System.Net;
using System.Text.Json;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// A select field's options arranged in families ("Sport &amp; Wellness", "Lifestyle"…), and the
/// one-click member interests catalogue built on them.
/// </summary>
/// <remarks>
/// A club keeps its members' interests to find what they have in common and bring them together.
/// Thirty options in one row could not be read; four families of a few each can. The bodies are
/// the ones the client sends (src/app/api/customFields.ts).
/// </remarks>
public class CustomFieldFamiliesTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage res, string step, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, $"{step} should answer {(int)expected}, got {(int)res.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private sealed record Club(CustomWebApplicationFactory App, HttpClient Owner, Guid OwnerId, Guid Org);

    private static async Task<Club> ClubAsync(CustomWebApplicationFactory app)
    {
        var (owner, ownerId) = await SignInAsync(app, "miguel@pavillon46.ch");
        var org = await CreateAsync(app, ownerId, "Pavillon 46");
        owner.In(org);
        return new Club(app, owner, ownerId, org);
    }

    private static async Task<HttpClient> TeammateAsync(Club club, string email, OrgMemberRole role)
    {
        var (client, id) = await SignInAsync(club.App, email);
        await AddMemberAsync(club.App, club.Org, id, role);
        return client.In(club.Org);
    }

    private static List<(string Name, List<string> Options)> Families(JsonElement field) =>
        field.GetProperty("optionGroups").ValueKind == JsonValueKind.Null
            ? new()
            : field.GetProperty("optionGroups").EnumerateArray()
                .Select(g => (g.GetProperty("name").GetString()!, g.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToList()))
                .ToList();

    private static List<string> Options(JsonElement field) =>
        field.GetProperty("options").EnumerateArray().Select(o => o.GetString()!).ToList();

    [Fact]
    public async Task AFieldKeepsItsOptionsInFamilies_InTheFieldsOrder_AndAReadOnlyTeammateSeesThem()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);

        var field = await Json(await club.Owner.PostAsync("/api/custom-fields", Body(new
        {
            entityType = "member", label = "Hobbies", type = "multiselect",
            options = new[] { "Golf", "Wine", "Opera", "Tennis", "Chess" },
            // Spelled as people type, and out of order: kept as the field spells them, in its order.
            optionGroups = new object[]
            {
                new { name = "  Sport ", options = new[] { "tennis", "GOLF" } },
                new { name = "Culture", options = new[] { "Opera" } },
                new { name = "Later", options = Array.Empty<string>() },
            },
        })), "a field with families");
        Families(field).Should().BeEquivalentTo(new[]
        {
            ("Sport", new List<string> { "Golf", "Tennis" }),
            ("Culture", new List<string> { "Opera" }),
            ("Later", new List<string>()),
        }, o => o.WithStrictOrdering());

        // Miguel's role is read-only: the families are his to see, as every list is.
        var viewer = await TeammateAsync(club, "viewer@pavillon46.ch", OrgMemberRole.Viewer);
        var read = await Json(await viewer.GetAsync("/api/custom-fields?entityType=member"), "the fields, read-only");
        Families(read.EnumerateArray().Single()).Select(f => f.Name).Should().Equal("Sport", "Culture", "Later");
        (await viewer.PutAsync($"/api/custom-fields/{field.GetProperty("id").GetGuid()}", Body(new { optionGroups = (object?)null })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "families are arranged by whoever may manage settings");

        // A field without families says so with null, as it always did.
        var plain = await Json(await club.Owner.PostAsync("/api/custom-fields", Body(new
        {
            entityType = "lead", label = "Channel", type = "select", options = new[] { "Web", "Fair" },
        })), "a field without families");
        plain.GetProperty("optionGroups").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task FamiliesThatDoNotFitTheFieldAreRefused_AndNothingIsSaved()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var options = new[] { "Golf", "Wine", "Opera" };

        async Task Refused(object optionGroups, string message, string type = "multiselect")
        {
            var res = await club.Owner.PostAsync("/api/custom-fields", Body(new { entityType = "member", label = "Hobbies", type, options, optionGroups }));
            var body = await res.Content.ReadAsStringAsync();
            res.StatusCode.Should().Be(HttpStatusCode.BadRequest, body);
            body.Should().Contain(message);
        }

        await Refused(new[] { new { name = " ", options } }, "Each family needs a name of 1 to 60 characters");
        await Refused(new[] { new { name = new string('x', 61), options } }, "Each family needs a name of 1 to 60 characters");
        await Refused(new[] { new { name = "Sport", options = new[] { "Golf" } }, new { name = "sport", options = new[] { "Wine" } } },
            "Two families are called “sport”");
        await Refused(Enumerable.Range(1, 21).Select(i => new { name = $"Family {i}", options = Array.Empty<string>() }).ToArray(),
            "at most 20 families");
        await Refused(new[] { new { name = "Sport", options = new[] { "Polo" } } }, "“Polo” is not one of the field's options");
        await Refused(new[] { new { name = "Sport", options = new[] { "Golf" } }, new { name = "Leisure", options = new[] { "golf" } } },
            "“Golf” is in two families");
        await Refused(new[] { new { name = "Sport", options = Array.Empty<string>() } }, "Only a dropdown or multiple choice field", type: "text");

        (await Json(await club.Owner.GetAsync("/api/custom-fields?entityType=member"), "fields")).GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task RenamingOrRemovingAnOption_TakesItOutOfItsFamily_AndTheRestStay()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var field = await Json(await club.Owner.PostAsync("/api/custom-fields", Body(new
        {
            entityType = "member", label = "Hobbies", type = "multiselect",
            options = new[] { "Golf", "Tennis", "Wine", "Opera" },
            optionGroups = new[] { new { name = "Sport", options = new[] { "Golf", "Tennis" } }, new { name = "Lifestyle", options = new[] { "Wine" } } },
        })), "the field");
        var id = field.GetProperty("id").GetGuid();

        // As the settings page sends options: Tennis renamed, Wine gone, Golf's case changed. No families sent.
        var changed = await Json(await club.Owner.PutAsync($"/api/custom-fields/{id}", Body(new { options = new[] { "golf", "Tennis & padel", "Opera" } })), "options changed");
        Options(changed).Should().Equal("golf", "Tennis & padel", "Opera");
        Families(changed).Should().BeEquivalentTo(new[]
        {
            ("Sport", new List<string> { "golf" }),
            ("Lifestyle", new List<string>()),
        }, o => o.WithStrictOrdering(), "an option still offered stays in its family; a renamed or removed one leaves it");

        // A label changed alone leaves the families as they are.
        Families(await Json(await club.Owner.PutAsync($"/api/custom-fields/{id}", Body(new { label = "Interests" })), "label"))
            .Select(f => f.Name).Should().Equal("Sport", "Lifestyle");

        // Families sent with the options replace them; null takes them all off.
        var regrouped = await Json(await club.Owner.PutAsync($"/api/custom-fields/{id}", Body(new
        {
            options = new[] { "golf", "Tennis & padel", "Opera" },
            optionGroups = new[] { new { name = "Sport", options = new[] { "golf", "Tennis & padel" } } },
        })), "families sent");
        Families(regrouped).Should().ContainSingle().Which.Options.Should().Equal("golf", "Tennis & padel");
        (await Json(await club.Owner.PutAsync($"/api/custom-fields/{id}", Body(new { optionGroups = (object?)null })), "families taken off"))
            .GetProperty("optionGroups").ValueKind.Should().Be(JsonValueKind.Null);

        // A field that stops having options stops having families.
        var text = await Json(await club.Owner.PutAsync($"/api/custom-fields/{id}", Body(new { type = "text" })), "now text");
        text.GetProperty("optionGroups").ValueKind.Should().Be(JsonValueKind.Null);
    }

    private static readonly string[] Catalogue =
    {
        "Golf", "Tennis & padel", "Horse riding", "Sailing & boating", "Skiing & mountain sports", "Wellness & spa",
        "Fitness & personal coaching", "Cycling",
        "Wine", "Fine dining", "Cigars & spirits", "Fine watchmaking", "Classic & luxury cars", "Art & collecting", "Fashion & design",
        "Classical music & opera", "Luxury travel", "Hunting & fishing", "Family activities",
        "Networking & business", "Investment & wealth management", "Philanthropy", "Personal development", "Talks & conferences",
    };

    [Fact]
    public async Task SettingUpMemberInterests_MakesTheFieldOnMembersAndLeads_InFourFamilies_AndAgainChangesNothing()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        await Json(await club.Owner.PostAsync("/api/custom-fields", Body(new { entityType = "member", label = "Locker", type = "text" })), "another member field");

        var setUp = await Json(await club.Owner.PostAsync("/api/custom-fields/presets/interests", null), "set up interests");
        setUp.GetProperty("changed").GetBoolean().Should().BeTrue();
        var fields = setUp.GetProperty("fields").EnumerateArray().ToList();
        fields.Select(f => f.GetProperty("entityType").GetString()).Should().Equal("member", "lead");
        foreach (var made in fields)
        {
            made.GetProperty("created").GetBoolean().Should().BeTrue();
            var field = made.GetProperty("field");
            field.GetProperty("key").GetString().Should().Be("interests", "the same key on both, so a lead's interests come along when they join");
            field.GetProperty("label").GetString().Should().Be("Interests");
            field.GetProperty("type").GetString().Should().Be("multiselect");
            Options(field).Should().Equal(Catalogue);
            Families(field).Select(f => (f.Name, f.Options.Count)).Should().Equal(
                ("Sport & Wellness", 8), ("Lifestyle", 7), ("Culture & Travel", 4), ("Business & Engagement", 5));
        }
        var members = await Json(await club.Owner.GetAsync("/api/custom-fields?entityType=member"), "member fields");
        members.EnumerateArray().Select(f => f.GetProperty("label").GetString()).Should().Equal("Locker", "Interests");

        var again = await Json(await club.Owner.PostAsync("/api/custom-fields/presets/interests", null), "set up again");
        again.GetProperty("changed").GetBoolean().Should().BeFalse();
        again.GetProperty("fields").EnumerateArray().Should().OnlyContain(f => !f.GetProperty("created").GetBoolean()
            && f.GetProperty("optionsAdded").GetArrayLength() == 0 && f.GetProperty("familiesAdded").GetArrayLength() == 0);
        (await Json(await club.Owner.GetAsync("/api/custom-fields"), "all fields")).EnumerateArray()
            .Count(f => f.GetProperty("key").GetString() == "interests").Should().Be(2);
    }

    [Fact]
    public async Task AnInterestsFieldAlreadyThere_KeepsEverythingChosenInIt_AndGetsWhatItLacks()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var field = await Json(await club.Owner.PostAsync("/api/custom-fields", Body(new
        {
            entityType = "member", label = "Interests", type = "multiselect", options = new[] { "wine", "Chess", "Golf" },
            // The club put golf in a family of its own: setting up must not move it.
            optionGroups = new[] { new { name = "Outdoors", options = new[] { "Golf" } } },
        })), "their own interests field");
        field.GetProperty("key").GetString().Should().Be("interests");
        var member = (await Json(await club.Owner.PostAsync("/api/members", Body(new
        {
            firstName = "Léa", lastName = "Favre", email = "lea@example.ch", tier = "Gold", status = "Active",
        })), "a member")).GetProperty("id").GetGuid();
        (await club.Owner.PutAsync("/api/custom-fields/values", Body(new { entityType = "member", recordId = member, values = new { interests = new[] { "wine", "Chess" } } })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        var setUp = await Json(await club.Owner.PostAsync("/api/custom-fields/presets/interests", null), "set up interests");
        var onMembers = setUp.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("entityType").GetString() == "member");
        onMembers.GetProperty("created").GetBoolean().Should().BeFalse();
        onMembers.GetProperty("optionsAdded").GetArrayLength().Should().Be(Catalogue.Length - 2, "wine and golf were there, ignoring case");
        onMembers.GetProperty("optionsGrouped").EnumerateArray().Select(o => o.GetString()).Should().Equal("wine");
        var now = onMembers.GetProperty("field");
        now.GetProperty("label").GetString().Should().Be("Interests");
        Options(now).Take(3).Should().Equal("wine", "Chess", "Golf");
        Options(now).Should().HaveCount(Catalogue.Length + 1).And.NotContain("Wine", "kept as the club spelled it, once");
        var families = Families(now);
        families.Select(f => f.Name).Should().Equal("Outdoors", "Sport & Wellness", "Lifestyle", "Culture & Travel", "Business & Engagement");
        families[0].Options.Should().Equal("Golf");
        families[1].Options.Should().NotContain("Golf").And.HaveCount(7);
        families[2].Options.Should().StartWith("wine");
        families.SelectMany(f => f.Options).Should().NotContain("Chess", "an option of their own stays in no family");

        var values = await Json(await club.Owner.GetAsync($"/api/custom-fields/values?entityType=member&recordId={member}"), "her values");
        values.GetProperty("interests").EnumerateArray().Select(v => v.GetString()).Should().Equal("wine", "Chess");

        // The leads had none: theirs is made from the catalogue.
        setUp.GetProperty("fields").EnumerateArray().Single(f => f.GetProperty("entityType").GetString() == "lead")
            .GetProperty("created").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AnInterestsFieldOfAnotherKind_IsRefused_AndNeitherKindOfRecordChanges()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        await Json(await club.Owner.PostAsync("/api/custom-fields", Body(new { entityType = "lead", label = "Interests", type = "text" })), "a text field called Interests");

        var refused = await club.Owner.PostAsync("/api/custom-fields/presets/interests", null);
        var body = await refused.Content.ReadAsStringAsync();
        refused.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
        body.Should().Contain("not a multiple choice").And.Contain("Nothing was changed");
        (await Json(await club.Owner.GetAsync("/api/custom-fields?entityType=member"), "member fields")).GetArrayLength()
            .Should().Be(0, "the members' field is not made when the leads' cannot take the catalogue");
    }

    [Fact]
    public async Task OnlyWhoeverManagesSettingsSetsUpInterests_InAClubsWorkspace()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var viewer = await TeammateAsync(club, "viewer@pavillon46.ch", OrgMemberRole.Viewer);
        var sales = await TeammateAsync(club, "sales@pavillon46.ch", OrgMemberRole.Member);
        var manager = await TeammateAsync(club, "manager@pavillon46.ch", OrgMemberRole.Manager);

        (await viewer.PostAsync("/api/custom-fields/presets/interests", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var refused = await sales.PostAsync("/api/custom-fields/presets/interests", null);
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Your role here does not let you change custom fields");
        (await Json(await club.Owner.GetAsync("/api/custom-fields"), "fields")).GetArrayLength().Should().Be(0);

        await Json(await manager.PostAsync("/api/custom-fields/presets/interests", null), "a manager sets it up");

        // A personal workspace has no members to give interests to.
        var (alone, _) = await SignInAsync(app, "alone@example.ch");
        (await alone.PostAsync("/api/custom-fields/presets/interests", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}
