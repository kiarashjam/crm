using System.Net;
using System.Text.Json;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// The clubs within the club: one circle per option of the members' Interests field, with its
/// current members, who joined it lately, who is active at the club, and the events whose
/// invitation rounds were for it; a circle's own page with its members and those events; and
/// who may read them (everyone in the club, a read-only role included, and nobody else).
/// </summary>
/// <remarks>
/// Interests were recorded on each member and could be filtered on the Members list, but
/// nothing showed the groups they make, how big each is, or what the club did for them.
/// </remarks>
public class ClubCirclesTests
{
    private sealed class App : CustomWebApplicationFactory
    {
        public readonly MailServer Mail = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureAppConfiguration(config => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Email:FrontendBaseUrl"] = "https://crm.example.ch",
            }));
            builder.ConfigureTestServices(services => services.AddSingleton(Mail.Mock.Object));
        }

        public async Task SeedAsync(Action<AppDbContext> change)
        {
            using var scope = Services.CreateScope();
            await using var db = scope.ServiceProvider.EveryWorkspace();
            change(db);
            await db.SaveChangesAsync();
        }
    }

    private sealed record Club(HttpClient Owner, Guid OwnerId, Guid Org);

    private static async Task<JsonElement> Json(HttpResponseMessage res, string step, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, $"{step} should answer {(int)expected} — got {(int)res.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static async Task<Club> ClubAsync(CustomWebApplicationFactory app, string email = "olga@pavillon46.ch")
    {
        var (owner, ownerId) = await SignInAsync(app, email);
        var org = await CreateAsync(app, ownerId, "Pavillon 46");
        owner.In(org);
        return new Club(owner, ownerId, org);
    }

    private static async Task<HttpClient> JoinAsync(CustomWebApplicationFactory app, Club club, string email, string preset)
    {
        var (client, userId) = await SignInAsync(app, email);
        await AddMemberAsync(app, club.Org, userId, OrgMemberRole.Member);
        await Json(await club.Owner.PutAsync($"/api/organizations/{club.Org}/members/{userId}/permissions", Body(new { preset })), $"make {email} {preset}");
        return client.In(club.Org);
    }

    private static async Task<Guid> MemberAsync(Club club, string first, string last = "Keller", string status = "Active", string tier = "Gold",
        DateTime? joinedAtUtc = null, bool consent = false)
    {
        var id = (await Json(await club.Owner.PostAsync("/api/members", Body(new
        {
            firstName = first, lastName = last, email = $"{first.ToLowerInvariant()}@example.ch", tier, status,
            joinedAtUtc = joinedAtUtc ?? DateTime.UtcNow.AddYears(-2),
        })), $"add {first}")).GetProperty("id").GetGuid();
        if (consent)
            await Json(await club.Owner.PostAsync($"/api/members/{id}/consent", Body(new { channel = "email", purpose = "marketing", granted = true, source = "form" })), $"{first} agrees");
        return id;
    }

    private static async Task Interests(Club club, Guid memberId, params string[] interests) =>
        (await club.Owner.PutAsync("/api/custom-fields/values", Body(new { entityType = "member", recordId = memberId, values = new { interests } })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

    private static async Task FieldAsync(Club club, string label = "Interests", string type = "multiselect", params string[] options) =>
        await Json(await club.Owner.PostAsync("/api/custom-fields", Body(new
        {
            entityType = "member", label, type, options = options.Length > 0 ? options : new[] { "Wine", "Art", "Golf", "Sailing" },
        })), $"add the {label} field");

    private static async Task<Guid> EventAsync(Club club, string name, DateTime startAtUtc) =>
        (await Json(await club.Owner.PostAsync("/api/events", Body(new
        {
            name, startAtUtc, endAtUtc = startAtUtc.AddHours(3), capacity = 0, status = "Published",
        })), $"add {name}")).GetProperty("id").GetGuid();

    /// <summary>An invitation round for an event, kept as the send keeps it, inviting these members.</summary>
    private static void Round(AppDbContext db, Club club, Guid eventId, string audienceJson, params Guid[] invited)
    {
        var send = new ClubEventInvitationSend
        {
            Id = Guid.NewGuid(), OrganizationId = club.Org, EventId = eventId, AudienceJson = audienceJson, Status = ClubEventInvitationSendStatuses.Sent,
            Recipients = invited.Length, CreatedByUserId = club.OwnerId, CreatedAtUtc = DateTime.UtcNow, SentAtUtc = DateTime.UtcNow,
        };
        db.ClubEventInvitationSends.Add(send);
        foreach (var member in invited)
            db.ClubEventInvitations.Add(new ClubEventInvitation
            {
                Id = Guid.NewGuid(), OrganizationId = club.Org, EventId = eventId, MemberId = member, SendId = send.Id, MemberName = "Keller",
                TokenHash = Guid.NewGuid().ToString("N"), InvitedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow,
            });
    }

    /// <summary>A member's place on an event's list.</summary>
    private static void Place(AppDbContext db, Club club, Guid eventId, Guid memberId, string status, DateTime? registeredAtUtc = null) =>
        db.ClubEventRegistrations.Add(new ClubEventRegistration
        {
            Id = Guid.NewGuid(), OrganizationId = club.Org, EventId = eventId, MemberId = memberId, Name = "Keller", Status = status,
            RegisteredAtUtc = registeredAtUtc ?? DateTime.UtcNow.AddDays(-30), CreatedAtUtc = DateTime.UtcNow,
            CheckedInAtUtc = status == RegistrationStatuses.CheckedIn ? DateTime.UtcNow.AddDays(-20) : null, UpdatedAtUtc = DateTime.UtcNow,
        });

    private static void Visit(AppDbContext db, Club club, Guid memberId, int daysAgo) =>
        db.ClubVisits.Add(new ClubVisit
        {
            Id = Guid.NewGuid(), OrganizationId = club.Org, MemberId = memberId, MemberName = "Keller", MemberTier = "Gold", Venue = "Bar",
            VisitedAtUtc = DateTime.UtcNow.AddDays(-daysAgo),
        });

    [Fact]
    public async Task EachCircleComesUnderTheFamilyTheClubPutItsInterestIn()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        // The club's interests set up in one click: four families, on members and leads.
        await Json(await club.Owner.PostAsync("/api/custom-fields/presets/interests", null), "set up member interests");
        var anna = await MemberAsync(club, "Anna");
        await Interests(club, anna, "Wine", "Golf");

        var list = await Json(await club.Owner.GetAsync("/api/circles"), "the circles");
        var families = list.GetProperty("circles").EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!, c => c.GetProperty("family").GetString());
        families["Wine"].Should().Be("Lifestyle");
        families["Golf"].Should().Be("Sport & Wellness");
        families["Philanthropy"].Should().Be("Business & Engagement");

        var wine = await Json(await club.Owner.GetAsync("/api/circles/detail?option=wine"), "the Wine circle");
        (wine.GetProperty("name").GetString(), wine.GetProperty("family").GetString()).Should().Be(("Wine", "Lifestyle"));
    }

    /// <summary>When a member chose an option: the row for it dated this many days back.</summary>
    private static void Chosen(AppDbContext db, Guid memberId, string option, int daysAgo)
    {
        foreach (var row in db.CustomFieldEntries.Where(e => e.RecordId == memberId && e.TextKey == option))
            row.UpdatedAtUtc = DateTime.UtcNow.AddDays(-daysAgo);
    }

    private static Task<HttpResponseMessage> ListAsync(HttpClient client, string? field = null) =>
        client.GetAsync(field == null ? "/api/circles" : $"/api/circles?field={Uri.EscapeDataString(field)}");

    private static Task<HttpResponseMessage> DetailAsync(HttpClient client, string option, string? field = null) =>
        client.GetAsync($"/api/circles/detail?option={Uri.EscapeDataString(option)}{(field == null ? "" : $"&field={Uri.EscapeDataString(field)}")}");

    private static JsonElement Circle(JsonElement list, string name) =>
        list.GetProperty("circles").EnumerateArray().Single(c => c.GetProperty("name").GetString() == name);

    private static (int Members, int New, int Engaged, int Events) Figures(JsonElement circle) =>
        (circle.GetProperty("members").GetInt32(), circle.GetProperty("newThisMonth").GetInt32(),
            circle.GetProperty("engaged").GetInt32(), circle.GetProperty("eventsHeld").GetInt32());

    [Fact]
    public async Task EachOptionIsACircleOfTheCurrentMembersWhoHoldIt_LargestFirst_WithWhoHasNoInterestYet()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        await FieldAsync(club);
        var anna = await MemberAsync(club, "Anna");
        var bruno = await MemberAsync(club, "Bruno");
        var clara = await MemberAsync(club, "Clara");
        await MemberAsync(club, "Dario");
        var lena = await MemberAsync(club, "Lena", status: "Lapsed");
        var eva = await MemberAsync(club, "Eva", status: "Pending");
        var gone = await MemberAsync(club, "Gina");
        await Interests(club, anna, "Wine", "Golf");
        await Interests(club, bruno, "Wine");
        await Interests(club, clara, "Art");
        await Interests(club, lena, "Wine", "Sailing");
        await Interests(club, eva, "Golf");
        await Interests(club, gone, "Wine");
        // Erased at her request: the row stays for the books, and she is no one's circle any more.
        await app.SeedAsync(db => db.ClubMembers.Single(m => m.Id == gone).ErasedAtUtc = DateTime.UtcNow);

        var list = await Json(await ListAsync(club.Owner), "the circles");

        list.GetProperty("fieldKey").GetString().Should().Be("interests");
        list.GetProperty("fieldLabel").GetString().Should().Be("Interests");
        list.GetProperty("fieldFound").GetBoolean().Should().BeTrue();
        list.GetProperty("circles").EnumerateArray().Select(c => (c.GetProperty("name").GetString()!, c.GetProperty("members").GetInt32()))
            .Should().Equal(new[] { ("Wine", 2), ("Art", 1), ("Golf", 1), ("Sailing", 0) },
                "largest first, one size in the club's own order, and a lapsed, pending or erased member is in no circle");
        list.GetProperty("circles").EnumerateArray().Should().OnlyContain(c => c.GetProperty("family").ValueKind == JsonValueKind.Null,
            "the field has no option groups yet");
        list.GetProperty("currentMembers").GetInt32().Should().Be(4, "Anna, Bruno, Clara and Dario are the active members");
        list.GetProperty("withoutInterest").GetInt32().Should().Be(1, "Dario has no interest recorded yet");
    }

    [Fact]
    public async Task NewMembersAreThoseWhoChoseItOrJoinedInTheLast30Days_AndEngagedThoseWhoVisitedOrCameToAnEventIn90()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        await FieldAsync(club);
        var anna = await MemberAsync(club, "Anna");
        var bruno = await MemberAsync(club, "Bruno");
        var clara = await MemberAsync(club, "Clara", joinedAtUtc: DateTime.UtcNow.AddDays(-10));
        var dario = await MemberAsync(club, "Dario");
        await Interests(club, anna, "Wine");
        await Interests(club, bruno, "Wine", "Art");
        await Interests(club, clara, "Art");
        await Interests(club, dario, "Golf");
        var tasting = await EventAsync(club, "Autumn tasting", DateTime.UtcNow.AddDays(-20));
        var oldGala = await EventAsync(club, "Spring gala", DateTime.UtcNow.AddDays(-200));
        await app.SeedAsync(db =>
        {
            // Anna and Clara chose theirs two months ago; Bruno chose Wine two months ago and Art this week.
            Chosen(db, anna, "Wine", 60);
            Chosen(db, bruno, "Wine", 60);
            Chosen(db, clara, "Art", 60);
            Chosen(db, dario, "Golf", 60);
            // Anna visited ten days ago, Bruno four months ago; Clara came to the tasting; Dario only to a gala long ago.
            Visit(db, club, anna, 10);
            Visit(db, club, bruno, 120);
            Place(db, club, tasting, clara, RegistrationStatuses.CheckedIn);
            Place(db, club, tasting, bruno, RegistrationStatuses.NoShow);
            Place(db, club, oldGala, dario, RegistrationStatuses.CheckedIn);
        });

        var list = await Json(await ListAsync(club.Owner), "the circles");

        Figures(Circle(list, "Wine")).Should().Be((2, 0, 1, 0), "both chose it long ago, and only Anna has been in lately");
        Figures(Circle(list, "Art")).Should().Be((2, 2, 1, 0), "Bruno chose it this week and Clara joined the club ten days ago; Clara came to the tasting");
        Figures(Circle(list, "Golf")).Should().Be((1, 0, 0, 0), "a check-in two hundred days ago is not lately, nor is a no-show anything");
    }

    [Fact]
    public async Task AnEventIsHeldForACircleWhenOneOfItsInvitationRoundsChoseTheOption_ReadAsTheMembersListReadsConditions()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        await FieldAsync(club);
        await FieldAsync(club, "Languages", "multiselect", "French", "German");
        var anna = await MemberAsync(club, "Anna", consent: true);
        var bruno = await MemberAsync(club, "Bruno", consent: true);
        var clara = await MemberAsync(club, "Clara", consent: true);
        await Interests(club, anna, "Wine", "Golf");
        await Interests(club, bruno, "Wine");
        await Interests(club, clara, "Art");

        // A round sent the real way, for Wine and Art lovers: its audience is kept with the round.
        var dinner = await EventAsync(club, "Harvest dinner", DateTime.UtcNow.AddDays(7));
        var sent = await Json(await club.Owner.PostAsync($"/api/events/{dinner}/invitations/send",
            Body(new { sendId = Guid.NewGuid(), audience = new { fields = new[] { "interests:any:Wine|Art" } } })), "invite the Wine and Art circles");
        sent.GetProperty("recipients").GetInt32().Should().Be(3);

        var golfDay = await EventAsync(club, "Golf day", DateTime.UtcNow.AddDays(-40));
        var both = await EventAsync(club, "Wine and golf weekend", DateTime.UtcNow.AddDays(-10));
        var notWine = await EventAsync(club, "Beer evening", DateTime.UtcNow.AddDays(-5));
        var called = await EventAsync(club, "Cancelled tasting", DateTime.UtcNow.AddDays(3));
        var french = await EventAsync(club, "Soirée", DateTime.UtcNow.AddDays(-3));
        var broken = await EventAsync(club, "Broken round", DateTime.UtcNow.AddDays(-2));
        var twice = await EventAsync(club, "Two rounds", DateTime.UtcNow.AddDays(-1));
        await app.SeedAsync(db =>
        {
            db.ClubEvents.Single(e => e.Id == called).Status = ClubEventStatuses.Cancelled;
            Round(db, club, golfDay, """{"fields":["interests:is:Golf"]}""", anna);
            Round(db, club, both, """{"fields":["interests:all:Wine|Golf"],"statuses":["Active"]}""", anna);
            Round(db, club, notWine, """{"fields":["interests:none:Wine"]}""", clara);
            Round(db, club, called, """{"fields":["interests:any:Wine"]}""", anna, bruno);
            Round(db, club, french, """{"fields":["languages:any:Wine|French"]}""", anna);
            Round(db, club, broken, """{"fields":["interests:any:Wine" """, anna);
            Round(db, club, twice, """{"fields":["interests:any:wine"]}""", anna);
            Round(db, club, twice, """{"fields":["interests:any:Wine"]}""", bruno);
        });

        var list = await Json(await ListAsync(club.Owner), "the circles");

        Circle(list, "Wine").GetProperty("eventsHeld").GetInt32().Should().Be(3,
            "the dinner (any of Wine and Art), the weekend (all of Wine and Golf) and the event with two rounds for it, counted once; "
            + "not one that chose members without Wine, a cancelled one, a condition on another field, or a round that cannot be read");
        Circle(list, "Art").GetProperty("eventsHeld").GetInt32().Should().Be(1);
        Circle(list, "Golf").GetProperty("eventsHeld").GetInt32().Should().Be(2, "\"is Golf\" and \"all of Wine and Golf\" both choose Golf");
        Circle(list, "Sailing").GetProperty("eventsHeld").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task ACirclesPage_ListsItsMembersAndTheEventsHeldForIt_NewestFirst()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        await FieldAsync(club);
        var anna = await MemberAsync(club, "Anna", "Zeller", tier: "Platinum");
        var bruno = await MemberAsync(club, "Bruno", "Amsler", tier: "Silver");
        var clara = await MemberAsync(club, "Clara", "Moser");
        var lena = await MemberAsync(club, "Lena", "Favre", status: "Lapsed");
        await Interests(club, anna, "Wine");
        await Interests(club, bruno, "Wine");
        await Interests(club, clara, "Art");
        await Interests(club, lena, "Wine");
        var spring = await EventAsync(club, "Spring tasting", DateTime.UtcNow.AddDays(-150));
        var autumn = await EventAsync(club, "Autumn tasting", DateTime.UtcNow.AddDays(-20));
        var winter = await EventAsync(club, "Winter tasting", DateTime.UtcNow.AddDays(14));
        var yearAgo = await EventAsync(club, "Last year's dinner", DateTime.UtcNow.AddDays(-300));
        await app.SeedAsync(db =>
        {
            Visit(db, club, anna, 3);
            Visit(db, club, anna, 40);
            // Anna came to both tastings and to last year's dinner (more than six months ago).
            Place(db, club, spring, anna, RegistrationStatuses.CheckedIn);
            Place(db, club, autumn, anna, RegistrationStatuses.CheckedIn);
            Place(db, club, yearAgo, anna, RegistrationStatuses.CheckedIn);
            // Bruno had a seat at the autumn tasting and did not come; Lena (lapsed) came.
            Place(db, club, autumn, bruno, RegistrationStatuses.NoShow);
            Place(db, club, autumn, lena, RegistrationStatuses.CheckedIn);
            Round(db, club, spring, """{"fields":["interests:any:Wine"]}""", anna, bruno);
            Round(db, club, autumn, """{"fields":["interests:any:Wine"]}""", anna, bruno, lena);
            // The winter tasting: Anna cancelled, then registered again; Bruno is waiting for a seat.
            Round(db, club, winter, """{"fields":["interests:is:Wine"]}""", anna, bruno);
            Place(db, club, winter, anna, RegistrationStatuses.Cancelled, DateTime.UtcNow.AddDays(-3));
            Place(db, club, winter, anna, RegistrationStatuses.Reserved, DateTime.UtcNow.AddDays(-1));
            Place(db, club, winter, bruno, RegistrationStatuses.Waitlisted);
        });

        // The option is found ignoring case, and named as the field writes it.
        var wine = await Json(await DetailAsync(club.Owner, "wine"), "the Wine circle");

        wine.GetProperty("name").GetString().Should().Be("Wine");
        wine.GetProperty("fieldKey").GetString().Should().Be("interests");
        wine.GetProperty("fieldLabel").GetString().Should().Be("Interests");
        wine.GetProperty("family").ValueKind.Should().Be(JsonValueKind.Null);
        wine.GetProperty("engaged").GetInt32().Should().Be(1, "Anna visited and came lately");
        var members = wine.GetProperty("members").EnumerateArray().ToList();
        members.Select(m => m.GetProperty("name").GetString()).Should().Equal(new[] { "Bruno Amsler", "Anna Zeller" },
            "its current members by last name; Lena has lapsed");
        var annaRow = members.Single(m => m.GetProperty("id").GetGuid() == anna);
        annaRow.GetProperty("tier").GetString().Should().Be("Platinum");
        annaRow.GetProperty("status").GetString().Should().Be("Active");
        annaRow.GetProperty("lastVisitAtUtc").GetDateTime().Should().BeCloseTo(DateTime.UtcNow.AddDays(-3), TimeSpan.FromMinutes(5));
        annaRow.GetProperty("eventsAttended").GetInt32().Should().Be(2, "both tastings in the last six months, not last year's dinner");
        var brunoRow = members.Single(m => m.GetProperty("id").GetGuid() == bruno);
        brunoRow.GetProperty("lastVisitAtUtc").ValueKind.Should().Be(JsonValueKind.Null, "no visit of his was ever recorded");
        brunoRow.GetProperty("eventsAttended").GetInt32().Should().Be(0, "a no-show did not come");

        var events = wine.GetProperty("events").EnumerateArray().ToList();
        events.Select(e => e.GetProperty("title").GetString()).Should().Equal(new[] { "Winter tasting", "Autumn tasting", "Spring tasting" },
            "newest first, and only those whose rounds were for the circle");
        var winterRow = events[0];
        winterRow.GetProperty("eventId").GetGuid().Should().Be(winter);
        winterRow.GetProperty("status").GetString().Should().Be("Published");
        winterRow.GetProperty("startAtUtc").GetDateTime().Should().BeCloseTo(DateTime.UtcNow.AddDays(14), TimeSpan.FromMinutes(5));
        (winterRow.GetProperty("invited").GetInt32(), winterRow.GetProperty("coming").GetInt32(), winterRow.GetProperty("attended").GetInt32())
            .Should().Be((2, 1, 0), "Anna's latest place is a seat; waiting for one is not coming yet");
        var autumnRow = events[1];
        (autumnRow.GetProperty("invited").GetInt32(), autumnRow.GetProperty("coming").GetInt32(), autumnRow.GetProperty("attended").GetInt32())
            .Should().Be((3, 3, 2), "all three had a seat; Anna and Lena came, Bruno did not");

        var art = await Json(await DetailAsync(club.Owner, "Art"), "the Art circle");
        art.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("id").GetGuid()).Should().Equal(clara);
        art.GetProperty("events").GetArrayLength().Should().Be(0);
        var sailing = await Json(await DetailAsync(club.Owner, "Sailing"), "a circle with nobody in it yet");
        sailing.GetProperty("members").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task ACircleTheFieldDoesNotHaveIsNotFound_AndOneMustBeNamed()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        await FieldAsync(club);

        var polo = await Json(await DetailAsync(club.Owner, "Polo"), "an option the field does not have", HttpStatusCode.NotFound);
        polo.GetProperty("errorCode").GetString().Should().Be("Circles.NotFound");
        await Json(await DetailAsync(club.Owner, "Wine", field: "hobbies"), "a field the club does not have", HttpStatusCode.NotFound);
        await Json(await club.Owner.GetAsync("/api/circles/detail"), "no circle named", HttpStatusCode.BadRequest);
        await Json(await DetailAsync(club.Owner, "   "), "a blank circle", HttpStatusCode.BadRequest);
        await Json(await ListAsync(club.Owner, new string('k', 101)), "a key no field can have", HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task AClubWithoutTheInterestsFieldIsToldSo_AndAnotherMemberMultiselectCanBeNamed()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        var anna = await MemberAsync(club, "Anna");
        await MemberAsync(club, "Bruno");

        var none = await Json(await ListAsync(club.Owner), "the circles of a club with no interests field");
        none.GetProperty("fieldFound").GetBoolean().Should().BeFalse();
        none.GetProperty("fieldLabel").ValueKind.Should().Be(JsonValueKind.Null);
        none.GetProperty("circles").GetArrayLength().Should().Be(0);
        none.GetProperty("currentMembers").GetInt32().Should().Be(2);
        none.GetProperty("withoutInterest").GetInt32().Should().Be(2);

        // A single select called Interests is not a set of circles: a member holds one at most.
        await FieldAsync(club, "Interests", "select", "Wine", "Art");
        (await Json(await ListAsync(club.Owner), "a single select")).GetProperty("fieldFound").GetBoolean().Should().BeFalse();

        await FieldAsync(club, "Hobbies", "multiselect", "Chess", "Bridge");
        (await club.Owner.PutAsync("/api/custom-fields/values", Body(new { entityType = "member", recordId = anna, values = new { hobbies = new[] { "Bridge" } } })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);
        var hobbies = await Json(await ListAsync(club.Owner, "hobbies"), "another member multiselect");
        hobbies.GetProperty("fieldKey").GetString().Should().Be("hobbies");
        hobbies.GetProperty("fieldLabel").GetString().Should().Be("Hobbies");
        hobbies.GetProperty("circles").EnumerateArray().Select(c => (c.GetProperty("name").GetString()!, c.GetProperty("members").GetInt32()))
            .Should().Equal(("Bridge", 1), ("Chess", 0));
        hobbies.GetProperty("withoutInterest").GetInt32().Should().Be(1);
        (await Json(await DetailAsync(club.Owner, "Bridge", "hobbies"), "a hobby's circle")).GetProperty("members").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task EveryoneInTheClubReadsTheCircles_AReadOnlyRoleIncluded_AndNobodyOutsideIt()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        await FieldAsync(club);
        var anna = await MemberAsync(club, "Anna");
        await Interests(club, anna, "Wine");
        var miguel = await JoinAsync(app, club, "miguel@pavillon46.ch", "read_only");
        var desk = await JoinAsync(app, club, "desk@pavillon46.ch", "front_desk");

        foreach (var (client, who) in new[] { (miguel, "the read-only member"), (desk, "the front desk") })
        {
            Circle(await Json(await ListAsync(client), $"{who} reads the circles"), "Wine").GetProperty("members").GetInt32().Should().Be(1);
            (await Json(await DetailAsync(client, "Wine"), $"{who} opens a circle")).GetProperty("members").GetArrayLength().Should().Be(1);
        }

        // Someone from another club reads their own club's circles, and none of this one's.
        var (stranger, strangerId) = await SignInAsync(app, "stranger@elsewhere.ch");
        var theirs = await CreateAsync(app, strangerId, "Elsewhere");
        stranger.In(theirs);
        (await Json(await ListAsync(stranger), "their own circles")).GetProperty("fieldFound").GetBoolean().Should().BeFalse();
        await Json(await DetailAsync(stranger, "Wine"), "this club's circle from another club", HttpStatusCode.NotFound);
        // Naming this club in the header does not make them part of it: they are left with no workspace.
        stranger.In(club.Org);
        await Json(await ListAsync(stranger), "a club they are not in", HttpStatusCode.BadRequest);

        var anonymous = app.CreateClient().In(club.Org);
        await Json(await ListAsync(anonymous), "someone signed out", HttpStatusCode.Unauthorized);

        // A workspace with the club turned off has no circles, whoever asks.
        await Json(await club.Owner.PutAsync($"/api/organizations/{club.Org}/modules", Body(new { club = false })), "turn the club off");
        var off = await Json(await ListAsync(club.Owner), "the owner, with the club off", HttpStatusCode.Forbidden);
        off.GetProperty("errorCode").GetString().Should().Be("Module.Off");
        await Json(await DetailAsync(miguel, "Wine"), "the read-only member, with the club off", HttpStatusCode.Forbidden);
    }

    [Fact]
    public void AnAudienceIsForTheCirclesItsConditionsChoose()
    {
        CircleAudience.OptionsChosen("""{"fields":["interests:any:Wine|Art"]}""", "interests").Should().BeEquivalentTo("Wine", "Art");
        CircleAudience.OptionsChosen("""{"fields":["interests:is:Golf|Wine"]}""", "interests").Should().BeEquivalentTo(new[] { "Golf" },
            "\"is\" takes its first value, as the Members list does");
        CircleAudience.OptionsChosen("""{"fields":["interests:all:Wine|Golf","tier:is:Gold"]}""", "interests").Should().BeEquivalentTo("Wine", "Golf");
        CircleAudience.OptionsChosen("""{"fields":["interests:none:Wine","interests:not:Art","interests:empty","interests:set"]}""", "interests")
            .Should().BeEmpty("none of these chooses anyone by an option");
        CircleAudience.OptionsChosen("""{"viewId":"0b6a1b38-7d43-4bfa-9a6e-41f5d7b2ef10","view":{"id":"0b6a1b38-7d43-4bfa-9a6e-41f5d7b2ef10","name":"Wine lovers","tags":[],"allTags":false,"notTags":[],"fields":["interests:any:Wine"]}}""", "interests")
            .Should().BeEquivalentTo(new[] { "Wine" }, "a saved view's conditions, when the round kept them");
        CircleAudience.OptionsChosen("""{"fields":["Interests:any:Wine"]}""", "interests").Should().BeEmpty("a field's key is matched exactly, as the list matches it");
        CircleAudience.OptionsChosen("""{"fields":["interests:any:Wine" """, "interests").Should().BeEmpty("an audience that cannot be read");
        CircleAudience.OptionsChosen("{}", "interests").Should().BeEmpty();
        CircleAudience.OptionsChosen(null, "interests").Should().BeEmpty();
        CircleAudience.Condition("interests", "Fine dining").Should().Be("interests:any:Fine dining");
    }
}
