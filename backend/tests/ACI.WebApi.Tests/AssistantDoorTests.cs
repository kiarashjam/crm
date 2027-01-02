using System.Net;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Services.SignIn;
using ACI.WebApi.Middleware;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.ClaudeDoor;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// The door for Claude (docs/CLAUDE_CONNECTION.md): closed until it is switched on, opened by one
/// person for themselves and the workspaces they tick, and never more than that person may do in each.
/// </summary>
public class AssistantDoorTests
{
    /// <summary>Two clubs that let Claude in. Anna works in both, Marc on the hill only.</summary>
    private sealed record World(SsoApp App, HttpClient Owner, Guid Lake, Guid Hill, HttpClient Anna, Guid AnnaId, HttpClient Marc) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    private static async Task<World> OpenWorldAsync()
    {
        var app = new SsoApp().WithTheDoorOpen();
        var (owner, ownerId) = await app.SignInOwnerAsync();
        var (anna, annaId) = await SignInAsync(app, "anna@example.com");
        var (marc, marcId) = await SignInAsync(app, "marc@example.com");
        var lake = await CreateAsync(app, ownerId, "Lake Club");
        var hill = await CreateAsync(app, ownerId, "Hill Club");
        await AddMemberAsync(app, lake, annaId, OrgMemberRole.Member);
        await AddMemberAsync(app, hill, annaId, OrgMemberRole.Member);
        await AddMemberAsync(app, hill, marcId, OrgMemberRole.Member);
        await owner.LetClaudeInAsync(lake);
        await owner.LetClaudeInAsync(hill);
        return new World(app, owner, lake, hill, anna, annaId, marc);
    }

    private static async Task ShouldWorkAsync(HttpClient client, string because = "")
    {
        var res = await client.GetAsync("/api/tasks");
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{because} {await res.Content.ReadAsStringAsync()}");
    }

    // ── closed by default ──────────────────────────────────────────────────

    [Theory]
    [InlineData(null, null, false, false)]
    [InlineData("", "true", false, true)]
    [InlineData("https://claude.example.com", null, true, false)]
    [InlineData("https://claude.example.com/", "true", true, true)]
    [InlineData("https://claude.example.com", "yes", true, false)]
    public async Task TheTwoSettingsOpenTheDoor(string? address, string? changes, bool open, bool mayChange)
    {
        await using var app = new CustomWebApplicationFactory().WithWebHostBuilder(host => host.ConfigureAppConfiguration(config =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ASSISTANT_HUB_URL"] = address, ["ASSISTANT_CHANGES"] = changes })));

        app.Door().IsOpen.Should().Be(open);
        app.Door().Changes.Should().Be(mayChange);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("http://claude.example.com")]
    [InlineData("https://claude.example.com/elsewhere")]
    [InlineData("https://claude.example.com?to=elsewhere")]
    [InlineData("https://claude.example.com@elsewhere.example")]
    [InlineData("claude.example.com")]
    public async Task Closed_EveryAddressOfTheDoorRefuses_AndTheRestIsUnchanged(string? address)
    {
        await using var app = new SsoApp();
        app.Door().HubUrl = address;
        var (owner, ownerId) = await SignInAsync(app, "owner@example.com");
        var club = await CreateAsync(app, ownerId, "Lake Club");

        await (await owner.GetAsync("/api/assistant")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await (await owner.AllowAsync(club)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await (await owner.DeleteAsync("/api/assistant")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await (await app.TradeAsync("a code")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await (await app.OpenAsync("a key")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await (await app.EndAsync("a key")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await (await owner.PutAsync($"/api/organizations/{club}/claude", Body(new { on = true }))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");

        await ShouldWorkAsync(owner.In(club));
        (await owner.PostAsync("/api/tasks", Body(new { title = "Call the florist" }))).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ClosingTheDoorStopsSessionsThatWereOpenedBefore()
    {
        await using var world = await OpenWorldAsync();
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake);
        await ShouldWorkAsync(claude);

        world.App.Door().HubUrl = null;

        await (await claude.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await ShouldWorkAsync(world.Anna.In(world.Lake), "a person's own session has nothing to do with it");
    }

    // ── the whole way ──────────────────────────────────────────────────────

    [Fact]
    public async Task APersonLetsClaudeIn_AndSeesItUntilTheyDisconnectIt()
    {
        await using var world = await OpenWorldAsync();
        var closed = await CreateAsync(world.App, world.AnnaId, "Anna's bakery");
        // Marc has connected his: that is not on her page, and not hers to end.
        var marcs = await world.App.ClaudeAsync(world.Marc, world.Hill);

        using (var before = await JsonAsync(await world.Anna.GetAsync("/api/assistant")))
        {
            var page = before.RootElement;
            page.GetProperty("open").GetBoolean().Should().BeTrue();
            page.GetProperty("changes").GetBoolean().Should().BeTrue();
            page.GetProperty("cancelTo").GetString().Should().Be($"{Hub}/connect/back/crm");
            page.GetProperty("account").GetProperty("email").GetString().Should().Be("anna@example.com");
            page.GetProperty("connections").GetArrayLength().Should().Be(0);
            page.GetProperty("signInAgain").GetBoolean().Should().BeFalse();
            page.GetProperty("places").EnumerateArray()
                .Select(p => (p.GetProperty("id").GetGuid(), p.GetProperty("name").GetString(), p.GetProperty("open").GetBoolean(), p.GetProperty("owner").GetString()))
                .Should().Equal((closed, "Anna's bakery", false, "anna@example.com"), (world.Hill, "Hill Club", true, Owner), (world.Lake, "Lake Club", true, Owner));
        }

        string key;
        using (var connected = await JsonAsync(await world.App.TradeAsync(await world.Anna.CodeAsync(world.Lake))))
        {
            var answer = connected.RootElement;
            key = KeysIn(connected).Should().ContainSingle().Subject.Value;
            answer.GetProperty("access").GetString().Should().Be("read");
            var place = answer.GetProperty("keys")[0].GetProperty("place");
            (place.GetProperty("id").GetGuid(), place.GetProperty("name").GetString()).Should().Be((world.Lake, "Lake Club"));
            answer.GetProperty("account").GetProperty("id").GetGuid().Should().Be(world.AnnaId);
            answer.GetProperty("account").GetProperty("email").GetString().Should().Be("anna@example.com");
            answer.GetProperty("account").GetProperty("name").GetString().Should().Be("anna@example.com");
        }
        using (var session = await JsonAsync(await world.App.OpenAsync(key)))
            session.RootElement.GetProperty("expiresAt").GetDateTime().Should().BeCloseTo(DateTime.UtcNow.AddMinutes(10), TimeSpan.FromSeconds(30));
        var claude = await world.App.ClaudeAsync(key);
        await ShouldWorkAsync(claude);

        using (var during = await JsonAsync(await world.Anna.GetAsync("/api/assistant")))
        {
            var connection = during.RootElement.GetProperty("connections").EnumerateArray().Should().ContainSingle().Subject;
            connection.GetProperty("access").GetString().Should().Be("read");
            connection.GetProperty("place").GetString().Should().Be("Lake Club");
            connection.GetProperty("since").GetDateTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
            connection.GetProperty("lastUsed").GetDateTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(30));
            connection.GetProperty("until").GetDateTime().Should().BeCloseTo(DateTime.UtcNow.AddDays(90), TimeSpan.FromSeconds(30));
        }

        (await world.Anna.DeleteAsync("/api/assistant")).StatusCode.Should().Be(HttpStatusCode.NoContent);
        await (await claude.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        using (var after = await JsonAsync(await world.Anna.GetAsync("/api/assistant")))
            after.RootElement.GetProperty("connections").GetArrayLength().Should().Be(0);
        await ShouldWorkAsync(marcs);
    }

    [Fact]
    public async Task TheDatabaseHoldsNeitherTheCodeNorTheKey()
    {
        await using var world = await OpenWorldAsync();
        var code = await world.Anna.CodeAsync(world.Lake);
        (await world.App.Services.Read(db => db.AuthChallenges.Single())).Should()
            .Match<Domain.Entities.AuthChallenge>(c => c.KeyHash != code && !c.Payload.Contains(code) && !c.Payload.Contains(Verifier));

        using var connected = await JsonAsync(await world.App.TradeAsync(code));
        var key = KeysIn(connected).Single().Value;
        key.Should().HaveLength(43, "256 random bits, base64url");
        (await world.App.Services.Read(db => db.AssistantConnections.Single().KeyHash)).Should().HaveLength(64).And.NotContain(key);
        (await world.App.Services.Read(db => db.AuthChallenges.Count())).Should().Be(0);
    }

    // ── allowing ───────────────────────────────────────────────────────────

    [Fact]
    public async Task ASignInOfMoreThanTenMinutesAgoIsNotEnoughToAllow()
    {
        await using var world = await OpenWorldAsync();
        world.App.Clock.Ahead = TimeSpan.FromMinutes(9.5);
        (await world.Anna.AllowAsync(world.Lake)).StatusCode.Should().Be(HttpStatusCode.OK);

        world.App.Clock.Ahead = TimeSpan.FromMinutes(10.5);

        await (await world.Anna.AllowAsync(world.Lake)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "sign_in_again");
        using var page = await JsonAsync(await world.Anna.GetAsync("/api/assistant"));
        page.RootElement.GetProperty("signInAgain").GetBoolean().Should().BeTrue("the page asks before the person has chosen anything");
    }

    [Fact]
    public async Task ASessionFromBeforeANewPasswordCannotAllow_EvenWhileThisServerStillTakesIt()
    {
        // The password was changed on another instance, so this one takes the old session for up
        // to half a minute more (SecurityStampCache). Whoever holds it must not get ninety days.
        await using var world = await OpenWorldAsync();
        await ShouldWorkAsync(world.Anna, "this caches the stamp");
        await world.App.ChangeAsync(db => db.Users.Single(u => u.Id == world.AnnaId).SecurityStamp = "changed-elsewhere");

        await (await world.Anna.AllowAsync(world.Lake)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "sign_in_again");
    }

    [Fact]
    public async Task OnlyAWorkspaceOfTheirsThatLetsClaudeInCanBeAllowed()
    {
        await using var world = await OpenWorldAsync();
        await world.Owner.LetClaudeInAsync(world.Lake, on: false);

        await (await world.Anna.AllowAsync(world.Lake)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await (await world.Marc.AllowAsync(world.Lake)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
        await world.Owner.LetClaudeInAsync(world.Lake);
        await (await world.Marc.AllowAsync(world.Lake)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open", "he does not work there");
        (await world.Marc.AllowAsync(world.Hill)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WhatThePageSendsIsChecked()
    {
        await using var world = await OpenWorldAsync();
        foreach (var body in new object[]
        {
            new { access = "read", places = new[] { world.Lake } },
            new { challenge = "too-short", access = "read", places = new[] { world.Lake } },
            new { challenge = new string('!', 43), access = "read", places = new[] { world.Lake } },
            new { challenge = Challenge, access = "everything", places = new[] { world.Lake } },
            new { challenge = Challenge, access = "read" },
            new { challenge = Challenge, access = "read", places = Array.Empty<Guid>() },
            new { challenge = Challenge, access = "read", places = new[] { "Lake Club" } },
            new { challenge = Challenge, access = "read", places = new[] { $"{world.Lake}", "" } },
            new { challenge = Challenge, access = "read", places = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()) },
        })
            await (await world.Anna.PostAsync("/api/assistant/allow", Body(body))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid", body.ToString()!);
        await (await world.App.OpenAsync("a key", "everything")).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
    }

    // ── several workspaces ─────────────────────────────────────────────────

    [Fact]
    public async Task OnePressAllowsEveryWorkspaceThatIsTicked_EachWithAKeyOfItsOwn()
    {
        await using var world = await OpenWorldAsync();
        foreach (var (home, title) in new[] { (world.Lake, "At the lake"), (world.Hill, "On the hill") })
            (await world.Anna.In(home).PostAsync("/api/tasks", Body(new { title }))).StatusCode.Should().Be(HttpStatusCode.OK);

        // The same one twice is one.
        var keys = await world.App.KeysAsync(world.Anna, [world.Lake, world.Hill, world.Lake]);

        keys.Keys.Should().BeEquivalentTo([world.Lake, world.Hill]);
        keys.Values.Should().OnlyHaveUniqueItems();
        async Task<IEnumerable<string?>> TasksAsync(HttpClient claude)
        {
            using var read = await JsonAsync(await claude.GetAsync("/api/tasks"));
            return [.. read.RootElement.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("title").GetString())];
        }
        var (lake, hill) = (await world.App.ClaudeAsync(keys[world.Lake]), await world.App.ClaudeAsync(keys[world.Hill]));
        (await TasksAsync(lake)).Should().Equal("At the lake");
        (await TasksAsync(hill)).Should().Equal("On the hill");
        using (var page = await JsonAsync(await world.Anna.GetAsync("/api/assistant")))
            page.RootElement.GetProperty("connections").EnumerateArray().Select(c => c.GetProperty("place").GetString()).Should().BeEquivalentTo("Lake Club", "Hill Club");

        // Leaving one ends that one. Disconnecting ends them all.
        await HappensAsync(world, "no longer a member");
        await (await lake.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await (await world.App.OpenAsync(keys[world.Lake])).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        (await TasksAsync(hill)).Should().Equal(["On the hill"], "she still works there");
        await HappensAsync(world, "disconnected");
        await (await hill.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
    }

    [Fact]
    public async Task WhatIsTickedIsAllowedTogetherOrNotAtAll()
    {
        // With a part of it Claude would miss records, and nobody would know why.
        await using var world = await OpenWorldAsync();
        var bakery = await CreateAsync(world.App, world.AnnaId, "Anna's bakery");
        foreach (var (other, why) in new[] { (bakery, "it does not let Claude in"), (Guid.NewGuid(), "there is no such workspace") })
            await (await world.Anna.AllowAsync([world.Lake, other])).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open", why);
        await (await world.Marc.AllowAsync([world.Hill, world.Lake])).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open", "he works on the hill only");

        // Two minutes later one of them may be over.
        var code = await world.Anna.CodeAsync([world.Hill, world.Lake]);
        await HappensAsync(world, "no longer a member");
        await (await world.App.TradeAsync(code)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        (await world.App.Services.Read(db => db.AssistantConnections.Count())).Should().Be(0);

        // And one that wants a sign-in with Google or Microsoft says so, whatever the other one takes.
        (await world.Owner.PutAsync($"/api/organizations/{world.Hill}/sso", Body(new { required = true, domains = Array.Empty<string>() })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        await AddMemberAsync(world.App, world.Lake, world.AnnaId, OrgMemberRole.Member);
        var refused = await world.Anna.AllowAsync([world.Lake, world.Hill]);
        await refused.ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "sso_required");
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Hill Club").And.NotContain("Lake Club");
        (await (await world.App.SessionOfAsync(world.AnnaId, SignInMethods.Sso)).AllowAsync([world.Lake, world.Hill])).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ASessionSaysToWhichWorkspacesThePersonBelongs_SoThatClaudeCanSayWhereItDidNotLook()
    {
        await using var world = await OpenWorldAsync();
        var bakery = await CreateAsync(world.App, world.AnnaId, "Anna's bakery");
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        async Task<IEnumerable<(Guid, string?, bool)>> PlacesAsync()
        {
            using var session = await JsonAsync(await world.App.OpenAsync(key));
            session.RootElement.GetProperty("places").GetRawText().Should().NotContain("@", "whose they are is not said here");
            return [.. session.RootElement.GetProperty("places").EnumerateArray()
                .Select(p => (p.GetProperty("id").GetGuid(), p.GetProperty("name").GetString(), p.GetProperty("open").GetBoolean()))];
        }

        (await PlacesAsync()).Should().Equal((bakery, "Anna's bakery", false), (world.Hill, "Hill Club", true), (world.Lake, "Lake Club", true));

        await world.App.ChangeAsync(db => db.OrganizationMembers.Remove(db.OrganizationMembers.Single(m => m.UserId == world.AnnaId && m.OrganizationId == world.Hill)));
        (await PlacesAsync()).Should().Equal((bakery, "Anna's bakery", false), (world.Lake, "Lake Club", true));
    }

    [Fact]
    public async Task ASessionSaysWhoseItIs_ByTheAddressAndTheNameOfToday()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        async Task<(Guid, string?, string?)> AccountAsync()
        {
            using var session = await JsonAsync(await world.App.OpenAsync(key));
            var account = session.RootElement.GetProperty("account");
            return (account.GetProperty("id").GetGuid(), account.GetProperty("email").GetString(), account.GetProperty("name").GetString());
        }

        (await AccountAsync()).Should().Be((world.AnnaId, "anna@example.com", "anna@example.com"), "the same three as with the key");

        await world.App.ChangeAsync(db =>
        {
            var anna = db.Users.Single(u => u.Id == world.AnnaId);
            (anna.Email, anna.Name) = ("anna.frei@example.com", "Anna Frei");
        });
        (await AccountAsync()).Should().Be((world.AnnaId, "anna.frei@example.com", "Anna Frei"));
    }

    // ── the code ───────────────────────────────────────────────────────────

    [Fact]
    public async Task ACodeWorksOnce_WithItsVerifier_ForTwoMinutes()
    {
        await using var world = await OpenWorldAsync();

        var used = await world.Anna.CodeAsync(world.Lake);
        (await world.App.TradeAsync(used)).StatusCode.Should().Be(HttpStatusCode.OK);
        await (await world.App.TradeAsync(used)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");

        var guessed = await world.Anna.CodeAsync(world.Lake);
        await (await world.App.TradeAsync(guessed, "somebody-elses-verifier")).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await world.App.TradeAsync(guessed)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid", "a wrong verifier uses the code up");

        var inTime = await world.Anna.CodeAsync(world.Lake);
        world.App.Clock.Ahead = TimeSpan.FromSeconds(115);
        (await world.App.TradeAsync(inTime)).StatusCode.Should().Be(HttpStatusCode.OK);
        var late = await world.Anna.CodeAsync(world.Lake);
        world.App.Clock.Ahead = TimeSpan.FromSeconds(115 + 121);
        await (await world.App.TradeAsync(late)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
    }

    [Theory]
    [InlineData("disconnected")]
    [InlineData("new password")]
    [InlineData("no longer a member")]
    [InlineData("workspace closed to Claude")]
    public async Task ACodeIsWorthNothing_OnceWhatItWasGivenForIsOver(string what)
    {
        await using var world = await OpenWorldAsync();
        var code = await world.Anna.CodeAsync(world.Lake);

        await HappensAsync(world, what);

        await (await world.App.TradeAsync(code)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        (await world.App.Services.Read(db => db.AssistantConnections.Count())).Should().Be(0);
    }

    // ── the key, and sessions opened with it ───────────────────────────────

    [Theory]
    [InlineData("disconnected")]
    [InlineData("new password")]
    [InlineData("no longer a member")]
    [InlineData("workspace closed to Claude")]
    [InlineData("connected while the workspace was being closed")]
    [InlineData("ninety days later")]
    public async Task AConnectionEnds_ForItsKeyAndForASessionOpenedBefore(string what)
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        var claude = await world.App.ClaudeAsync(key);
        await ShouldWorkAsync(claude);

        await HappensAsync(world, what);

        await (await claude.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await (await world.App.OpenAsync(key)).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await (await world.App.OpenAsync("a key nobody was given")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended", "a stolen key learns nothing");
    }

    /// <summary>What ends a connection. The new password is saved without this instance noticing, as when another one takes the reset.</summary>
    private static Task HappensAsync(World world, string what) => what switch
    {
        "disconnected" => world.Anna.DeleteAsync("/api/assistant"),
        "new password" => world.App.ChangeAsync(db => db.Users.Single(u => u.Id == world.AnnaId).SecurityStamp = "changed-elsewhere"),
        "no longer a member" => world.App.ChangeAsync(db => db.OrganizationMembers.Remove(db.OrganizationMembers.Single(m => m.UserId == world.AnnaId && m.OrganizationId == world.Lake))),
        "workspace closed to Claude" => world.Owner.LetClaudeInAsync(world.Lake, on: false),
        // The switch ends the connections it finds; one made in the same moment is still there.
        "connected while the workspace was being closed" => world.App.ChangeAsync(db => db.Organizations.Single(o => o.Id == world.Lake).ClaudeForTeam = false),
        "ninety days later" => Task.FromResult(world.App.Clock.Ahead = TimeSpan.FromDays(90) + TimeSpan.FromSeconds(1)),
        _ => throw new ArgumentOutOfRangeException(nameof(what), what, null),
    };

    [Fact]
    public async Task SomebodyWhoLeftAndIsAddedAgainAllowsClaudeAgain()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        var claude = await world.App.ClaudeAsync(key);
        await HappensAsync(world, "no longer a member");
        await AddMemberAsync(world.App, world.Lake, world.AnnaId, OrgMemberRole.Member);

        await (await claude.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await (await world.App.OpenAsync(key)).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await ShouldWorkAsync(await world.App.ClaudeAsync(world.Anna, world.Lake));
    }

    [Fact]
    public async Task APasswordResetEndsClaudeToo()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        var claude = await world.App.ClaudeAsync(key);
        var browser = world.App.CreateClient();
        await browser.PostAsync("/api/auth/forgot-password", Body(new { email = "anna@example.com" }));

        (await browser.PostAsync("/api/auth/reset-password", Body(new { token = world.App.ResetToken("anna@example.com"), password = "a brand new passphrase" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        (await claude.GetAsync("/api/tasks")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        await (await world.App.OpenAsync(key)).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
    }

    [Fact]
    public async Task ANewSessionSecretEndsEveryConnection()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        var token = (await world.App.ClaudeAsync(key)).DefaultRequestHeaders.Authorization;
        var code = await world.Anna.CodeAsync(world.Lake);

        await using var restarted = world.App.WithAnotherSessionSecret();

        await (await restarted.OpenAsync(key)).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await (await restarted.TradeAsync(code)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        var claude = restarted.CreateClient();
        claude.DefaultRequestHeaders.Authorization = token;
        (await claude.GetAsync("/api/tasks")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var anna = await restarted.SessionOfAsync(world.AnnaId, SignInMethods.Password);
        using var page = await JsonAsync(await anna.GetAsync("/api/assistant"));
        page.RootElement.GetProperty("connections").GetArrayLength().Should().Be(0, "her page says so too");
        await ShouldWorkAsync(await restarted.ClaudeAsync(anna, world.Lake), "she can connect it again");
    }

    [Fact]
    public async Task DisconnectingEndsAllOfThePersonsConnections_AndNobodyElses()
    {
        await using var world = await OpenWorldAsync();
        var annas = new[] { await world.App.ClaudeAsync(world.Anna, world.Lake), await world.App.ClaudeAsync(world.Anna, world.Hill) };
        var marcs = await world.App.ClaudeAsync(world.Marc, world.Hill);

        (await world.Anna.DeleteAsync("/api/assistant")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        foreach (var claude in annas)
            await (await claude.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await ShouldWorkAsync(marcs);
    }

    [Fact]
    public async Task AKeyEndsItsOwnConnection_AndNoOther()
    {
        await using var world = await OpenWorldAsync();
        var keys = await world.App.KeysAsync(world.Anna, [world.Lake, world.Hill]);
        var (lake, hill) = (await world.App.ClaudeAsync(keys[world.Lake]), await world.App.ClaudeAsync(keys[world.Hill]));
        var marcs = await world.App.ClaudeAsync(world.Marc, world.Hill);
        // Allowed a moment ago and not traded yet: that is another connection, still to come.
        var code = await world.Anna.CodeAsync(world.Lake);

        await (await hill.PostAsync("/api/assistant/end", Body(new { key = keys[world.Lake] }))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        await ShouldWorkAsync(lake, "the key counts, and not whose session asks");
        (await world.App.EndAsync(keys[world.Lake])).StatusCode.Should().Be(HttpStatusCode.NoContent);

        await (await lake.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await (await world.App.OpenAsync(keys[world.Lake])).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        foreach (var other in new[] { hill, await world.App.ClaudeAsync(keys[world.Hill]), marcs }) await ShouldWorkAsync(other);
        using (var page = await JsonAsync(await world.Anna.GetAsync("/api/assistant")))
            page.RootElement.GetProperty("connections").EnumerateArray().Select(c => c.GetProperty("place").GetString()).Should().Equal(["Hill Club"], "her page says so too");
        (await world.App.TradeAsync(code)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task EndingAnswersTheSameWhateverTheKey()
    {
        await using var world = await OpenWorldAsync();
        var (standing, ended) = (await world.App.KeyAsync(world.Anna, world.Lake), await world.App.KeyAsync(world.Anna, world.Hill));

        foreach (var body in new object?[] { new { key = ended }, new { key = ended }, new { key = "a key nobody was given" }, new { key = "" }, new { key = (string?)null }, new { }, null })
        {
            var res = await world.App.CreateClient().PostAsync("/api/assistant/end", body == null ? null : Body(body));
            (res.StatusCode, await res.Content.ReadAsStringAsync()).Should().Be((HttpStatusCode.NoContent, ""), JsonSerializer.Serialize(body));
        }

        await ShouldWorkAsync(await world.App.ClaudeAsync(standing), "none of these was its key");
    }

    [Fact]
    public async Task WhatIsLoggedOfAConnectionNamesThePersonAndTheWorkspace_AndNeverTheKey()
    {
        await using var world = await OpenWorldAsync();
        var log = new CapturingLogger<AssistantConnections>();
        using var scope = world.App.Services.CreateScope();
        var connections = ActivatorUtilities.CreateInstance<AssistantConnections>(scope.ServiceProvider, log);

        var connected = await connections.ConnectAsync(new ConnectAssistantRequest(await world.Anna.CodeAsync(world.Lake), Verifier));
        var key = connected.Value.Keys.Single().Key;
        // The second time there is nothing left to end, and nobody was ever given the third.
        foreach (var sent in new[] { key, key, "a key nobody was given" }) await connections.EndByKeyAsync(new EndAssistantConnectionRequest(sent));
        await connections.EndAllAsync(world.AnnaId);

        log.Entries.Select(e => e.Message).Should().Equal(
            $"User {world.AnnaId} connected Claude to organization {world.Lake} (read)",
            $"Claude's side disconnected user {world.AnnaId} from organization {world.Lake}",
            $"User {world.AnnaId} disconnected Claude");
    }

    [Fact]
    public async Task ASessionThatNamesNoConnectionOfThisPersonInThisWorkspaceIsRefused()
    {
        await using var world = await OpenWorldAsync();
        await world.App.KeyAsync(world.Marc, world.Hill);
        await world.App.KeyAsync(world.Anna, world.Lake);
        var annas = await world.App.Services.Read(db => db.AssistantConnections.Single(c => c.UserId == world.AnnaId).Id);
        var marcs = await world.App.Services.Read(db => db.AssistantConnections.Single(c => c.UserId != world.AnnaId).Id);

        foreach (var (connection, why) in new[] { (Guid.NewGuid(), "there is no such connection"), (marcs, "it is somebody else's"), (annas, "it is for the lake") })
        {
            var session = new AssistantSession(connection, world.Hill, "read");
            using var scope = world.App.Services.CreateScope();
            var anna = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.FindAsync(world.AnnaId))!;
            var client = world.App.CreateClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", scope.ServiceProvider.GetRequiredService<ITokenService>()
                .GenerateAssistantToken(anna, session, SignInMethods.Password, DateTime.UtcNow.AddMinutes(10)));

            await (await client.GetAsync("/api/tasks")).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended", why);
        }
    }

    [Fact]
    public async Task ManyWrongKeysFromOneAddressDoNotKeepOthersOut()
    {
        await using var world = await OpenWorldAsync();
        async Task<HttpStatusCode> TryAsync(string from, string step = "session")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/assistant/{step}") { Content = Body(new { key = "a guess", access = "read" }) };
            // Behind the platform's own proxy every request comes from the proxy, which writes down who sent it.
            request.Headers.Add("X-Forwarded-For", $"198.51.100.7, {from}:50{Random.Shared.Next(100, 999)}");
            return (await world.App.CreateClient().SendAsync(request)).StatusCode;
        }

        var answers = new List<HttpStatusCode>();
        for (var i = 0; i < 601; i++) answers.Add(await TryAsync("203.0.113.1"));

        answers.Take(600).Should().AllBeEquivalentTo(HttpStatusCode.Unauthorized);
        answers.Last().Should().Be(HttpStatusCode.TooManyRequests);
        (await TryAsync("203.0.113.1", "end")).Should().Be(HttpStatusCode.TooManyRequests, "it is the same allowance");
        (await TryAsync("203.0.113.2")).Should().Be(HttpStatusCode.Unauthorized, "Claude's side is not the one that guessed");
        (await TryAsync("203.0.113.2", "end")).Should().Be(HttpStatusCode.NoContent);
    }

    // ── only listed addresses ──────────────────────────────────────────────

    private static IEnumerable<(string Method, string Route)> Addresses(WebApplicationFactory<Program> app) =>
        from endpoint in app.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
        from method in endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods is { Count: > 0 } methods ? methods : ["GET"]
        select (method, "/" + endpoint.RoutePattern.RawText!.TrimStart('/'));

    private static string Fill(string route) =>
        System.Text.RegularExpressions.Regex.Replace(route, @"\{([^}]+)\}", m => m.Value.Contains(":guid") ? Guid.NewGuid().ToString() : "1");

    [Fact]
    public async Task EveryAddressIsRefusedToClaude_UnlessItIsListed()
    {
        await using var world = await OpenWorldAsync();
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake, "change");
        var stranger = world.App.CreateClient();
        var listed = AssistantAddresses.Reading.Concat(AssistantAddresses.Changing).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unlisted = Addresses(world.App).Where(a => !listed.Contains($"{a.Method} {a.Route}")).ToList();
        unlisted.Should().HaveCountGreaterThan(400, "the routes should have been found");

        var letThrough = new List<string>();
        foreach (var (method, route) in unlisted)
        {
            HttpRequestMessage Request() => new(new HttpMethod(method), Fill(route)) { Content = method == "GET" ? null : Body(new { }) };
            var res = await claude.SendAsync(Request());
            // The member portal and /mcp take a sign-in of their own and do not look at the
            // team's sessions: Claude is a stranger there, and gets a stranger's answer.
            var refused = route.StartsWith("/api/portal/") || route == "/mcp"
                ? res.StatusCode != HttpStatusCode.OK && res.StatusCode == (await stranger.SendAsync(Request())).StatusCode
                : res.StatusCode == HttpStatusCode.Forbidden && (await res.Content.ReadAsStringAsync()).Contains("\"errorType\":\"not_for_assistant\"");
            if (!refused) letThrough.Add($"{method} {route}: {(int)res.StatusCode}");
        }

        letThrough.Should().BeEmpty();
    }

    [Fact]
    public async Task TheListsNameRealAddresses_AndLookingUpHoldsOnlyReads()
    {
        await using var app = new CustomWebApplicationFactory();
        var real = Addresses(app).Select(a => $"{a.Method} {a.Route}").ToHashSet(StringComparer.OrdinalIgnoreCase);

        AssistantAddresses.Reading.Concat(AssistantAddresses.Changing).Where(a => !real.Contains(a))
            .Should().BeEmpty("a line that matches nothing looks as if it let something through");
        AssistantAddresses.Reading.Should().OnlyContain(a => a.StartsWith("GET ") || a.StartsWith("POST /api/assistant/look/"));
        AssistantAddresses.Changing.Should().NotContain(a => a.StartsWith("GET ") || a.StartsWith("DELETE "));
    }

    [Fact]
    public async Task ASessionForLookingUpCannotChangeAnything()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake, "change");

        foreach (var claude in new[] { await world.App.ClaudeAsync(key), await world.App.ClaudeAsync(world.Anna, world.Lake) })
            foreach (var address in AssistantAddresses.Changing)
            {
                var (method, route) = (address.Split(' ')[0], address.Split(' ')[1]);
                await (await claude.SendAsync(new HttpRequestMessage(new HttpMethod(method), Fill(route)) { Content = Body(new { title = "Call the florist" }) }))
                    .ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant", address);
            }
        (await world.App.Services.Read(db => db.TaskItems.Count())).Should().Be(0);
    }

    [Fact]
    public async Task ChangesNeedThePersonsYes_AndTheSetting()
    {
        await using var world = await OpenWorldAsync();
        var reading = await world.App.KeyAsync(world.Anna, world.Lake);
        await (await world.App.OpenAsync(reading, "change")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "changes_off");

        var changing = await world.App.KeyAsync(world.Anna, world.Lake, "change");
        var claude = await world.App.ClaudeAsync(changing, "change");
        (await claude.PostAsync("/api/tasks", Body(new { title = "Call the florist" }))).StatusCode.Should().Be(HttpStatusCode.OK);

        world.App.Door().Changes = false;

        await (await claude.PostAsync("/api/tasks", Body(new { title = "Call the florist" }))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        await ShouldWorkAsync(claude, "it can still look things up");
        await (await world.App.OpenAsync(changing, "change")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "changes_off");
        await ShouldWorkAsync(await world.App.ClaudeAsync(changing));
        await (await world.Anna.AllowAsync(world.Lake, "change")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "changes_off");
    }

    // ── one workspace ──────────────────────────────────────────────────────

    [Fact]
    public async Task ASessionReadsAndWritesInItsOwnWorkspaceOnly_WhateverTheHeaderSays()
    {
        // A header that names no workspace of the caller's is dropped, and the request goes on in
        // their personal one with a 200 (OrganizationAccessMiddleware). Not for Claude.
        await using var world = await OpenWorldAsync();
        async Task<Guid> TaskAsync(HttpClient client, string title)
        {
            using var made = await JsonAsync(await client.PostAsync("/api/tasks", Body(new { title })));
            return made.RootElement.GetProperty("id").GetGuid();
        }
        await TaskAsync(world.Anna, "In Anna's personal workspace");
        await TaskAsync(world.Anna.In(world.Lake), "At the lake");
        await TaskAsync(world.Marc.In(world.Hill), "On the hill");

        foreach (var (person, home, own) in new[] { (world.Anna, world.Lake, "At the lake"), (world.Anna, world.Hill, "On the hill"), (world.Marc, world.Hill, "On the hill") })
        {
            var claude = await world.App.ClaudeAsync(person, home, "change");
            foreach (var header in new[] { null, world.Lake.ToString(), world.Hill.ToString(), Guid.NewGuid().ToString(), "not an id" })
            {
                claude.DefaultRequestHeaders.Remove("X-Organization-Id");
                if (header != null) claude.DefaultRequestHeaders.Add("X-Organization-Id", header);

                using var read = await JsonAsync(await claude.GetAsync("/api/tasks"));
                read.RootElement.GetProperty("items").EnumerateArray().Select(t => t.GetProperty("title").GetString()).Where(t => t != "From Claude")
                    .Should().Equal([own], $"the header says {header ?? "nothing"}");
                var written = await TaskAsync(claude, "From Claude");
                (await world.App.Services.Read(db => db.TaskItems.Single(t => t.Id == written).OrganizationId)).Should().Be(home, $"the header says {header ?? "nothing"}");
            }
        }
    }

    // ── the CRM's own rules, on top ────────────────────────────────────────

    [Fact]
    public async Task ClaudeMayDoNoMoreThanThePersonMay()
    {
        await using var world = await OpenWorldAsync();
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake, "change");
        Task SetAsync(OrgMemberRole role, params string[]? permissions) => world.App.ChangeAsync(db =>
        {
            var membership = db.OrganizationMembers.Single(m => m.UserId == world.AnnaId && m.OrganizationId == world.Lake);
            membership.Role = role;
            membership.Permissions = permissions is { Length: > 0 } ? MemberPermissions.Format(permissions.ToHashSet()) : null;
        });

        await SetAsync(OrgMemberRole.Viewer);
        await ShouldWorkAsync(claude);
        (await claude.PostAsync("/api/tasks", Body(new { title = "Call the florist" }))).StatusCode.Should().Be(HttpStatusCode.Forbidden, "she may only look");

        await SetAsync(OrgMemberRole.Member, MemberPermissions.FrontDesk);
        var desk = await claude.PostAsync("/api/tasks", Body(new { title = "Call the florist" }));
        desk.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await desk.Content.ReadAsStringAsync()).Should().Contain("Not allowed for your role");

        await world.App.ChangeAsync(db => db.Organizations.Single(o => o.Id == world.Lake).ClubModuleOff = true);
        var club = await claude.PostAsync("/api/assistant/look/club", Body(new { what = "spaces" }));
        club.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await club.Content.ReadAsStringAsync()).Should().Contain("Module.Off");

        (await world.App.Services.Read(db => db.TaskItems.Count())).Should().Be(0);
    }

    [Fact]
    public async Task AWorkspaceThatRequiresSingleSignOn_TreatsClaudeAsThePersonWhoAllowedIt()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        var claude = await world.App.ClaudeAsync(key);
        await ShouldWorkAsync(claude);

        (await world.Owner.PutAsync($"/api/organizations/{world.Lake}/sso", Body(new { required = true, domains = Array.Empty<string>() })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // She had signed in with a password, which does not get her in any more, or Claude.
        var refused = await claude.GetAsync("/api/tasks");
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Sso.Required");
        await (await world.App.OpenAsync(key)).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
        await (await world.Anna.AllowAsync(world.Lake)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "sso_required");
        async Task<IEnumerable<string?>> NeedAnotherSignInAsync(HttpClient person)
        {
            using var page = await JsonAsync(await person.GetAsync("/api/assistant"));
            return [.. page.RootElement.GetProperty("places").EnumerateArray().Where(p => p.GetProperty("ssoSignInNeeded").GetBoolean()).Select(p => p.GetProperty("name").GetString())];
        }
        (await NeedAnotherSignInAsync(world.Anna)).Should().Equal(["Lake Club"], "the page says so before she ticks it");

        var withGoogle = await world.App.SessionOfAsync(world.AnnaId, SignInMethods.Sso);
        (await NeedAnotherSignInAsync(withGoogle)).Should().BeEmpty();
        await ShouldWorkAsync(await world.App.ClaudeAsync(withGoogle, world.Lake));
        (await world.App.Services.Read(db => db.AssistantConnections.OrderBy(c => c.CreatedAtUtc).Select(c => c.SignInMethod).ToList()))
            .Should().Equal([SignInMethods.Password, SignInMethods.Sso], "each connection keeps how the person really signed in");
    }

    /// <summary>The door itself, which works in no workspace: the person's page, and Claude's side of it.</summary>
    private static readonly string[] TheDoorItself =
    [
        "GET /api/assistant", "DELETE /api/assistant", "POST /api/assistant/allow", "POST /api/assistant/connect", "POST /api/assistant/session", "POST /api/assistant/end",
    ];

    [Fact]
    public async Task AWorkspaceThatRequiresSingleSignOn_AsksForItAtEveryAddress_ExceptThoseOfTheDoorItself()
    {
        await using var world = await OpenWorldAsync();
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake, "change");
        (await world.Owner.PutAsync($"/api/organizations/{world.Lake}/sso", Body(new { required = true, domains = Array.Empty<string>() })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        async Task<bool> AsksForItAsync(HttpClient client, string method, string route)
        {
            using var request = new HttpRequestMessage(new HttpMethod(method), Fill(route)) { Content = method == "GET" ? null : Body(new { }) };
            var res = await client.SendAsync(request);
            return res.StatusCode == HttpStatusCode.Forbidden && (await res.Content.ReadAsStringAsync()).Contains("\"errorCode\":\"Sso.Required\"");
        }

        // Anna signed in with a password, when she let Claude in and in her own browser.
        var (openToClaude, open) = (new List<string>(), new List<string>());
        foreach (var address in AssistantAddresses.Reading.Concat(AssistantAddresses.Changing))
            if (!await AsksForItAsync(claude, address.Split(' ')[0], address.Split(' ')[1])) openToClaude.Add(address);
        openToClaude.Should().BeEmpty();

        foreach (var (method, route) in Addresses(world.App).Where(a => a.Route.StartsWith("/api/assistant", StringComparison.OrdinalIgnoreCase)))
            if (!await AsksForItAsync(world.Anna.In(world.Lake), method, route)) open.Add($"{method} {route}");
        open.Should().BeEquivalentTo(TheDoorItself);

        var withGoogle = await world.App.ClaudeAsync(await world.App.SessionOfAsync(world.AnnaId, SignInMethods.Sso), world.Lake);
        (await withGoogle.GetAsync("/api/assistant/look/people")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task WhatClaudeDoesIsRecordedUnderThePersonsName_AsDoneThroughClaude()
    {
        await using var world = await OpenWorldAsync();
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake, "change");

        (await claude.PostAsync("/api/tasks", Body(new { title = "Call the florist" }))).StatusCode.Should().Be(HttpStatusCode.OK);

        (await world.App.Services.Read(db => db.TaskItems.Single().UserId)).Should().Be(world.AnnaId);
        var line = await world.App.Services.Read(db => db.AuditEvents.Single(e => e.OrganizationId == world.Lake && e.EntityType == "task"));
        line.ActorName.Should().Be("anna@example.com (Claude)");
        line.ActorUserId.Should().Be(world.AnnaId);
    }

    [Theory]
    [InlineData("lead")]
    [InlineData("contact")]
    [InlineData("deal")]
    [InlineData("contact", "lead")]
    public async Task ACallThatClaudeWritesDownIsALineInTheHistoryOfWhatItIsOn(params string[] on)
    {
        await using var world = await OpenWorldAsync();
        var records = on.ToDictionary(kind => kind, _ => Guid.NewGuid());
        await world.App.ChangeAsync(db =>
        {
            foreach (var (kind, id) in records)
                db.Add<object>(kind switch
                {
                    "lead" => new Lead { Id = id, UserId = world.AnnaId, OrganizationId = world.Lake, Name = "The lead" },
                    "contact" => new Contact { Id = id, UserId = world.AnnaId, OrganizationId = world.Lake, Name = "The contact" },
                    _ => new Deal { Id = id, UserId = world.AnnaId, OrganizationId = world.Lake, Name = "The deal", Value = "4000" },
                });
        });
        var fields = records.ToDictionary(r => $"{r.Key}Id", r => (object)r.Value);
        fields["type"] = "call";
        fields["body"] = "Wants to visit.";
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake, "change");

        (await claude.PostAsync("/api/activities", Body(fields))).StatusCode.Should().Be(HttpStatusCode.OK);
        // What Anna writes down herself says so already.
        (await world.Anna.In(world.Lake).PostAsync("/api/activities", Body(fields))).StatusCode.Should().Be(HttpStatusCode.OK);

        var lines = await world.App.Services.Read(db => db.AuditEvents.Where(e => e.Action == "updated").ToList());
        lines.Select(l => (l.EntityType, l.EntityId, l.EntityLabel, l.Summary, l.ActorName, l.OrganizationId)).Should().BeEquivalentTo(
            records.Select(r => (r.Key, (Guid?)r.Value, $"The {r.Key}", "Call added", "anna@example.com (Claude)", (Guid?)world.Lake)));
    }

    [Fact]
    public async Task ClaudeHearsHowManyOweSomething_NotWhoNorHowMuch()
    {
        await using var world = await OpenWorldAsync();
        var (now, nora) = (DateTime.UtcNow, Guid.NewGuid());
        await world.App.ChangeAsync(db =>
        {
            db.ClubMembers.Add(new ClubMember { Id = nora, OrganizationId = world.Lake, OwnerUserId = world.AnnaId, FirstName = "Nora", LastName = "Meier", Tier = "Gold", Status = "Active", JoinedAtUtc = now.AddDays(-90) });
            db.ClubCharges.Add(new ClubCharge
            {
                Id = Guid.NewGuid(), OrganizationId = world.Lake, MemberId = nora, MemberName = "Nora Meier", Description = "Dues", Amount = 4321, PostedAtUtc = now.AddDays(-30), DueAtUtc = now.AddDays(-5), CreatedAtUtc = now,
            });
        });
        await world.App.ChangeAsync(db => db.OrganizationMembers.Single(m => m.UserId == world.AnnaId && m.OrganizationId == world.Lake).Role = OrgMemberRole.Manager);
        world.Anna.In(world.Lake);
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake);

        (await world.Anna.GetStringAsync("/api/agent/brief")).Should().Contain("Nora Meier").And.Contain("321.00");
        (await claude.GetStringAsync("/api/agent/brief")).WithoutRandomDigits().Should().NotContain("Nora").And.NotContain("321.00").And.NotContain("4321");
        using var brief = await JsonAsync(await claude.GetAsync("/api/agent/brief"));
        var owing = brief.RootElement.GetProperty("now").GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("key").GetString() == "owing");
        (owing.GetProperty("count").GetInt32(), owing.GetProperty("lines").GetArrayLength()).Should().Be((1, 0));
    }

    [Fact]
    public async Task ClaudeReadsATaskWithoutItsDescription_WhereTheClubsRulesWriteWhatAMemberOwes()
    {
        await using var world = await OpenWorldAsync();
        world.Anna.In(world.Lake);
        (await world.Anna.PostAsync("/api/tasks", Body(new { title = "Member at risk: Nora Meier", description = "CHF 4'321.00 past its due date." }))).EnsureSuccessStatusCode();
        var claude = await world.App.ClaudeAsync(world.Anna, world.Lake);

        (await world.Anna.GetStringAsync("/api/tasks")).Should().Contain("past its due date");
        (await claude.GetStringAsync("/api/tasks")).Should().Contain("Member at risk: Nora Meier").And.NotContain("past its due date");
    }

    [Fact]
    public void TheBriefOfThisMorningIsNotForClaude_BecauseItIsOneTextWithTheNamesInIt()
    {
        var brief = new MorningBriefView(new MorningBriefDto("2027-01-12", "Europe/Zurich", "Lake Club", "1 member past due.", [], 0), new SentMorningBrief(DateTime.UtcNow, "Nora Meier owes CHF 4,321.00", false, false));

        brief.WithoutDebts().ThisMorning.Should().BeNull();
    }

    // ── the workspace's switch ─────────────────────────────────────────────

    [Fact]
    public async Task OnlySomeoneWhoManagesTheSettingsLetsClaudeIn_AndTurningItOffIsFinalForTheConnectionsItHad()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);

        foreach (var person in new[] { world.Anna, world.Marc })
            (await person.PutAsync($"/api/organizations/{world.Lake}/claude", Body(new { on = false }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await ShouldWorkAsync(await world.App.ClaudeAsync(key));

        var hill = await world.App.ClaudeAsync(world.Marc, world.Hill);
        await world.Owner.LetClaudeInAsync(world.Lake, on: false);
        await world.Owner.LetClaudeInAsync(world.Lake);

        await (await world.App.OpenAsync(key)).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended", "a connection that ended stays ended");
        await ShouldWorkAsync(hill, "another workspace's connections are its own");
    }

    [Fact]
    public async Task AConnectionMadeWhileTheWorkspaceWasBeingClosedDoesNotComeAliveWhenItOpensAgain()
    {
        await using var world = await OpenWorldAsync();
        var key = await world.App.KeyAsync(world.Anna, world.Lake);
        await HappensAsync(world, "connected while the workspace was being closed");

        await world.Owner.LetClaudeInAsync(world.Lake);

        await (await world.App.OpenAsync(key)).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");
    }

    [Fact]
    public async Task OnlySomeoneWhoRunsThePlatformOpensAWorkspace_AndWhoeverManagesItClosesIt()
    {
        await using var world = await OpenWorldAsync();
        // Anybody can register, make a workspace of their own and manage it.
        var bakery = await CreateAsync(world.App, world.AnnaId, "Anna's bakery");
        Task<HttpResponseMessage> OpenAsync(HttpClient person) => person.PutAsync($"/api/organizations/{bakery}/claude", Body(new { on = true }));
        async Task<bool> MayOpenAsync(HttpClient person)
        {
            using var status = await JsonAsync(await person.GetAsync("/api/assistant"));
            return status.RootElement.GetProperty("mayOpen").GetBoolean();
        }

        (await MayOpenAsync(world.Anna)).Should().BeFalse();
        await (await OpenAsync(world.Anna)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "platform_admins_only");
        (await MayOpenAsync(world.Owner)).Should().BeTrue();
        (await OpenAsync(world.Owner)).IsSuccessStatusCode.Should().BeFalse("running the platform is not managing the bakery");
        (await world.App.Services.Read(db => db.Organizations.Single(o => o.Id == bakery).ClaudeForTeam)).Should().BeFalse();

        await world.App.ChangeAsync(db => db.Organizations.Single(o => o.Id == bakery).ClaudeForTeam = true);
        await world.Anna.LetClaudeInAsync(bakery, on: false);
        (await world.App.Services.Read(db => db.Organizations.Single(o => o.Id == bakery).ClaudeForTeam)).Should().BeFalse();
    }

    [Fact]
    public async Task AWorkspaceStartsClosedToClaude()
    {
        await using var app = new SsoApp().WithTheDoorOpen();
        var (owner, ownerId) = await SignInAsync(app, "owner@example.com");
        var club = await CreateAsync(app, ownerId, "Lake Club");

        await (await owner.AllowAsync(club)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_open");
    }
}
