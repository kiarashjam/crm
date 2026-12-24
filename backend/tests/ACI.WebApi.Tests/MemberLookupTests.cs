using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// GET /api/members/lookup, which Claude's sessions may read: enough to recognise a member and
/// prepare for them. The list of members (GET /api/members) also holds their dues, their balance
/// and the staff's notes, so Claude does not get that one.
/// </summary>
public class MemberLookupTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static ClubMember Member(Guid club, string first, string last, int renewsInDays = 200, string status = "Active") => new()
    {
        Id = Guid.NewGuid(), OrganizationId = club, FirstName = first, LastName = last, Email = $"{first}@example.com".ToLowerInvariant(), Phone = "+41 21 000 00 00",
        Tier = "Gold", Status = status, JoinedAtUtc = Now.AddYears(-3), RenewsAtUtc = Now.AddDays(renewsInDays),
        DuesAmount = 4200m, HouseAccountBalance = -123.45m, Notes = "Prefers the corner table",
    };

    private static async Task<(CustomWebApplicationFactory App, HttpClient Client, Guid Club)> ClubAsync(params Func<Guid, ClubMember>[] members)
    {
        var app = new CustomWebApplicationFactory();
        var (owner, ownerId) = await SignInAsync(app, "owner@example.com");
        var club = await CreateAsync(app, ownerId, "Lake Club");
        var (desk, deskId) = await SignInAsync(app, "desk@example.com");
        await AddMemberAsync(app, club, deskId, OrgMemberRole.Member);
        await app.ChangeAsync(db => db.ClubMembers.AddRange(members.Select(m => m(club))));
        return (app, desk.In(club), club);
    }

    private static async Task<List<string>> NamesAsync(HttpClient client, string query)
    {
        using var found = await ClaudeDoor.JsonAsync(await client.GetAsync($"/api/members/lookup?{query}"));
        return found.RootElement.GetProperty("items").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).ToList();
    }

    [Fact]
    public async Task ItSaysWhoAMemberIsAndWhenTheyComeNext_AndNothingAboutMoneyNotesOrHowToReachThem()
    {
        var (app, client, club) = await ClubAsync(c => Member(c, "Marie", "Dupont"));
        await using var _ = app;
        await app.ChangeAsync(db =>
        {
            foreach (var (days, what, status) in new[] { (-1, "Bar", ReservationStatuses.Completed), (1, "Spa", ReservationStatuses.Cancelled), (3, "Salon", ReservationStatuses.Confirmed), (9, "Court 1", ReservationStatuses.Pending) })
                db.ClubReservations.Add(new ClubReservation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, MemberId = db.ClubMembers.Single().Id, MemberName = "Marie Dupont", ResourceId = Guid.NewGuid(), ResourceName = what,
                    PartySize = 4, StartAtUtc = Now.AddDays(days), EndAtUtc = Now.AddDays(days).AddHours(2), Status = status, Notes = "Allergic to nuts",
                });
        });

        using var found = await ClaudeDoor.JsonAsync(await client.GetAsync("/api/members/lookup?name=Marie"));

        var member = found.RootElement.GetProperty("items").EnumerateArray().Single();
        member.EnumerateObject().Select(p => p.Name).Should().Equal("id", "name", "tier", "status", "joinedAtUtc", "renewsAtUtc", "nextBooking");
        var booking = member.GetProperty("nextBooking");
        booking.EnumerateObject().Select(p => p.Name).Should().Equal("startAtUtc", "resourceName", "partySize");
        booking.GetProperty("resourceName").GetString().Should().Be("Salon", "the cancelled one is not coming, and the other is later");
    }

    [Fact]
    public async Task ItFindsEveryWordInAnyOrder_AndShowsTwentyAtMostWithHowManyThereAre()
    {
        var many = Enumerable.Range(1, 25).Select(i => (Func<Guid, ClubMember>)(c => Member(c, $"Guest{i:00}", "Meier")));
        var (app, client, _) = await ClubAsync([c => Member(c, "Marie", "Dupont"), c => Member(c, "Marc", "Dupont"), .. many]);
        await using var _app = app;

        (await NamesAsync(client, "name=Dupont%20Marie")).Should().Equal("Marie Dupont");
        (await NamesAsync(client, "name=Dupont")).Should().Equal("Marc Dupont", "Marie Dupont");
        (await NamesAsync(client, "name=nobody")).Should().BeEmpty();
        using var meiers = await ClaudeDoor.JsonAsync(await client.GetAsync("/api/members/lookup?name=Meier"));
        meiers.RootElement.GetProperty("items").GetArrayLength().Should().Be(20);
        meiers.RootElement.GetProperty("total").GetInt32().Should().Be(25);
    }

    [Fact]
    public async Task ItLeavesOutErasedMembersAndOtherWorkspaces_AndIsNotTheWholeList()
    {
        var elsewhere = Guid.NewGuid();
        var (app, client, _) = await ClubAsync(
            c => Member(c, "Marie", "Dupont"),
            c => { var erased = Member(c, "Erased", "member 12"); erased.ErasedAtUtc = Now; return erased; },
            _ => Member(elsewhere, "Marius", "Elsewhere"));
        await using var _app = app;

        (await NamesAsync(client, "name=Mar")).Should().Equal("Marie Dupont");
        (await NamesAsync(client, "name=Erased")).Should().BeEmpty();
        foreach (var query in new[] { "", "name=", "name=%20", "name=m" })
            (await client.GetAsync($"/api/members/lookup?{query}")).StatusCode.Should().Be(HttpStatusCode.BadRequest, query);
    }

    [Fact]
    public async Task RenewalsComingUpAreTheOnesTheMorningBriefCounts_SoonestFirst()
    {
        var (app, client, club) = await ClubAsync(
            c => Member(c, "Later", "Active", 25), c => Member(c, "Sooner", "Active", 5), c => Member(c, "Far", "Active", 60),
            c => Member(c, "Over", "Active", -3), c => Member(c, "Left", "Lapsed", 5, status: "Lapsed"), c => Member(c, "Leaving", "Active", 7));
        await using var _ = app;
        await app.ChangeAsync(db =>
        {
            var leaving = db.ClubMembers.Single(m => m.FirstName == "Leaving");
            db.ClubRenewals.Add(new ClubRenewal
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = leaving.Id, Source = RenewalSources.Membership, EndsAtUtc = leaving.RenewsAtUtc, Stage = RenewalStages.Lapsed,
            });
        });

        (await NamesAsync(client, "renewsWithinDays=30")).Should().Equal(["Sooner Active", "Later Active"], "who is marked not renewing on the board is not coming up");
        (await NamesAsync(client, "renewsWithinDays=30&name=Later")).Should().Equal("Later Active");
    }

    [Fact]
    public async Task ItIsPartOfTheClubModule()
    {
        var (app, client, club) = await ClubAsync(c => Member(c, "Marie", "Dupont"));
        await using var _ = app;
        await app.ChangeAsync(db => db.Organizations.Single(o => o.Id == club).ClubModuleOff = true);

        var res = await client.GetAsync("/api/members/lookup?name=Marie");

        res.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("errorCode").GetString().Should().Be("Module.Off");
    }
}
