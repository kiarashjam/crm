using System.Net;
using System.Text.Json;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.LookWorld;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What Claude changes at the club: a check-in, a booking, a place at an event and a renewal's mark. All of it stands under
/// the person's name, its answers hold nothing that is closed to Claude, and what moves money stays in the app.
/// </summary>
public class AssistantClubChangesTests
{
    private sealed record World(SsoApp App, HttpClient Owner, Guid Club) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();

        /// <summary>Claude, allowed to make changes, for a colleague of this role.</summary>
        public async Task<HttpClient> ClaudeForAsync(string preset) => await App.ClaudeAsync(await ColleagueAsync(App, Owner, Club, preset), Club, "change");
    }

    private static async Task<World> OpenAsync()
    {
        var app = new SsoApp().WithTheDoorOpen();
        var (owner, ownerId) = await app.SignInOwnerAsync();
        var club = await CreateAsync(app, ownerId, "Lake Club");
        await owner.LetClaudeInAsync(club);
        return new World(app, owner.In(club), club);
    }

    private static string Fields(JsonElement answer) => string.Join(" ", answer.EnumerateObject().Select(p => p.Name));

    // ── check-ins ────────────────────────────────────────────────────────────

    [Fact]
    public async Task ACheckInIsWrittenDownWithItsPoints_AndTakenBackBothAreGone()
    {
        await using var world = await OpenAsync();
        var anna = await MemberAsync(world.Owner, "Anna");
        await AnswerAsync(await world.Owner.PostAsync("/api/visits", Body(new { memberId = anna, venue = "Bar", notes = "Lost her umbrella" })));
        var (desk, manager) = (await world.ClaudeForAsync("front_desk"), await world.ClaudeForAsync("manager"));
        Task<List<string>> VisitsAsync() => world.App.Services.Read(db => db.ClubVisits.OrderBy(v => v.VisitedAtUtc).Select(v => $"{v.Venue}, {v.GuestCount}, {v.PointsAwarded}").ToList());
        Task<List<int>> PointsAsync() => world.App.Services.Read(db => db.LoyaltyLedger.OrderBy(e => e.CreatedAtUtc).Select(e => e.Points).ToList());

        var visit = await AnswerAsync(await desk.PostAsync("/api/visits", Body(new { memberId = anna, venue = " spa", guestCount = 2 })));

        Fields(visit).Should().Be("id memberId name venue when guests points");
        $"{visit.GetProperty("name")}, {visit.GetProperty("venue")}, {visit.GetProperty("guests")}, {visit.GetProperty("points")}".Should().Be("Anna Keller, Spa, 2, 90", "the spa's 60, one and a half times for Gold");
        (await VisitsAsync()).Should().Equal("Bar, 0, 60", "Spa, 2, 90");
        (await PointsAsync()).Should().Equal(60, 90);

        var back = $"/api/visits/{visit.GetProperty("id")}/take-back";
        (await desk.PostAsync(back, null)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "the desk deletes no visit in the app either");
        Fields(await AnswerAsync(await manager.PostAsync(back, null))).Should().Be("id memberId name venue when guests points");
        (await manager.PostAsync(back, null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await VisitsAsync()).Should().Equal("Bar, 0, 60");
        (await PointsAsync()).Should().Equal(60);
        (await world.App.Services.Read(db => db.AuditEvents.Where(e => e.EntityId == anna && e.Action == "updated").OrderBy(e => e.CreatedAtUtc).Select(e => $"{e.ActorName}: {e.Summary}").ToList()))
            .Should().Equal("front_desk@example.com (Claude): Checked in: Spa", "manager@example.com (Claude): Check-in taken back: Spa");
    }

    [Fact]
    public async Task OnlyACheckInOfTheLastDay_AndOfThisClub_IsTakenBack()
    {
        await using var world = await OpenAsync();
        var (old, elsewhere) = (Guid.NewGuid(), Guid.NewGuid());
        await world.App.ChangeAsync(db => db.ClubVisits.AddRange(
            new ClubVisit { Id = old, OrganizationId = world.Club, MemberId = Guid.NewGuid(), MemberName = "Anna", Venue = "Bar", VisitedAtUtc = Now.AddHours(-25) },
            new ClubVisit { Id = elsewhere, OrganizationId = Guid.NewGuid(), MemberId = Guid.NewGuid(), MemberName = "Beat", Venue = "Bar", VisitedAtUtc = Now }));
        var claude = await world.ClaudeForAsync("manager");

        (await claude.PostAsync($"/api/visits/{old}/take-back", null)).StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await claude.PostAsync($"/api/visits/{elsewhere}/take-back", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await world.App.Services.Read(db => db.ClubVisits.Count())).Should().Be(2);
    }

    [Theory]
    [InlineData("""{ "notes": "In a bad mood" }""", HttpStatusCode.Forbidden, "not_for_assistant", "in the app")]
    [InlineData("""{ "awardPoints": false }""", HttpStatusCode.Forbidden, "not_for_assistant", "in the app")]
    [InlineData("""{ "pointsAwarded": 9000 }""", HttpStatusCode.Forbidden, "not_for_assistant", "in the app")]
    [InlineData("""{ "venue": "Restaurant" }""", HttpStatusCode.BadRequest, "unknown_choice", "Dining, Bar, Spa")]
    [InlineData("""{ "guestCount": -1 }""", HttpStatusCode.BadRequest, "invalid", "0 to 50")]
    [InlineData("""{ "guestCount": 51 }""", HttpStatusCode.BadRequest, "invalid", "0 to 50")]
    public async Task ACheckInTakesAVenueOfTheClubAndANumberOfGuests_AndNothingElse(string also, HttpStatusCode status, string errorType, string why)
    {
        await using var world = await OpenAsync();
        var anna = await MemberAsync(world.Owner, "Anna");
        var claude = await world.ClaudeForAsync("manager");

        var refused = await claude.PostAsync("/api/visits", new StringContent($$"""{ "memberId": "{{anna}}", {{also.TrimStart('{', ' ')}}""", System.Text.Encoding.UTF8, "application/json"));

        await refused.ShouldBeRefusedAsync(status, errorType);
        (await refused.Content.ReadAsStringAsync()).Should().Contain(why);
        (await (await world.ClaudeForAsync("sales_rep")).PostAsync("/api/visits", Body(new { memberId = anna }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await world.App.Services.Read(db => db.ClubVisits.Count())).Should().Be(0);
    }

    // ── bookings ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ABookingStandsUnderThePersonsName_AndWhatItCostIsNotSaidBack()
    {
        await using var world = await OpenAsync();
        var (library, anna) = (await SpaceAsync(world.Owner, "Library", 8, deposit: 25), await MemberAsync(world.Owner, "Anna"));
        var claude = await world.ClaudeForAsync("front_desk");

        var booked = await AnswerAsync(await BookAsync(claude, library, Day(3, 10), Day(3, 12), 4, anna));

        Fields(booked).Should().Be("id spaceId space memberId name privateEventId people starts ends state madeBy made cancelledAt cancelledBy version");
        (booked.GetProperty("name").GetString(), booked.GetProperty("state").GetString(), booked.GetProperty("madeBy").GetString()).Should().Be(("Anna Keller", "Confirmed", "front_desk@example.com (Claude)"));
        (await world.App.Services.Read(db => db.ClubCharges.Single(c => c.MemberId == anna).Amount)).Should().Be(25, "a deposit goes on the member's account, as from the app");

        var id = booked.GetProperty("id").GetGuid();
        var moved = await AnswerAsync(await claude.PutAsync($"/api/reservations/{id}", Body(new { startAtUtc = Day(3, 14), endAtUtc = Day(3, 16), version = booked.GetProperty("version") })));
        (await claude.PutAsync($"/api/reservations/{id}", Body(new { status = "Cancelled", version = booked.GetProperty("version") }))).StatusCode.Should().Be(HttpStatusCode.Conflict, "it changed since");
        var cancelled = await AnswerAsync(await claude.PutAsync($"/api/reservations/{id}", Body(new { status = "Cancelled", version = moved.GetProperty("version") })));
        (cancelled.GetProperty("state").GetString(), cancelled.GetProperty("cancelledBy").GetString()).Should().Be(("Cancelled", "front_desk@example.com (Claude)"));
        (await world.App.Services.Read(db => db.AuditEvents.Where(e => e.EntityId == anna && e.Action == "updated").OrderBy(e => e.CreatedAtUtc).Select(e => $"{e.ActorName}: {e.Summary}").ToList()))
            .Should().Equal("front_desk@example.com (Claude): Booking changed: Library", "front_desk@example.com (Claude): Booking cancelled: Library");
    }

    [Theory]
    [InlineData("""{ "status": "CheckedIn" }""")]
    [InlineData("""{ "status": " noshow " }""")]
    [InlineData("""{ "status": "Completed" }""")]
    [InlineData("""{ "notes": "" }""")]
    [InlineData("""{ "deposit": "waive", "depositReason": "A friend" }""")]
    [InlineData("""{ "memberId": "5d0b6a9e-0000-4000-8000-000000000001" }""")]
    [InlineData("""{ "guest": true, "memberName": "Nora" }""")]
    [InlineData("""{ "memberName": "Nora" }""")]
    public async Task WhoCame_WhatIsNoted_AndWhoABookingIsForStayInTheApp(string change)
    {
        await using var world = await OpenAsync();
        var (room, anna) = (await SpaceAsync(world.Owner, "Boardroom", 8), await MemberAsync(world.Owner, "Anna"));
        var booking = await IdAsync(BookAsync(world.Owner, room, Day(3, 10), Day(3, 11), 2, anna)); // one that is over is refused whatever is asked
        var claude = await world.ClaudeForAsync("manager");

        var refused = await claude.PutAsync($"/api/reservations/{booking}", new StringContent(change, System.Text.Encoding.UTF8, "application/json"));

        await refused.ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        (await refused.Content.ReadAsStringAsync()).Should().Contain("in the app");
        (await world.App.Services.Read(db => db.ClubReservations.Select(b => b.Status + ": " + b.Notes).Single())).Should().Be("Confirmed: allergic to the desk's jokes");
    }

    [Fact]
    public async Task ADepositIsNeverWaivedOrCalledPaid_AndWhoMayNotBookCannotThroughClaude()
    {
        await using var world = await OpenAsync();
        var (library, anna) = (await SpaceAsync(world.Owner, "Library", 8, deposit: 25), await MemberAsync(world.Owner, "Anna"));
        object Booking(string? deposit) => new { resourceId = library, memberId = anna, partySize = 2, startAtUtc = Day(3, 10), endAtUtc = Day(3, 11), status = "Confirmed", deposit, depositReason = "A friend", depositMethod = "Cash" };
        var manager = await world.ClaudeForAsync("manager");

        foreach (var deposit in new[] { "waive", "paid", "Waive " })
            await (await manager.PostAsync("/api/reservations", Body(Booking(deposit)))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant", deposit);
        (await (await world.ClaudeForAsync("sales_rep")).PostAsync("/api/reservations", Body(Booking(null)))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await world.App.Services.Read(db => db.ClubReservations.Count())).Should().Be(0);
    }

    [Fact]
    public async Task WhatIsOver_AndADraft_StayInTheApp()
    {
        await using var world = await OpenAsync();
        var (room, anna) = (await SpaceAsync(world.Owner, "Boardroom", 8), await MemberAsync(world.Owner, "Anna"));
        Task<Guid> EventAsync(int day, string status) => IdAsync(world.Owner.PostAsync("/api/events", Body(new { name = "Gala", startAtUtc = Day(day, 18), endAtUtc = Day(day, 21), status })));
        var claude = await world.ClaudeForAsync("manager");

        await (await BookAsync(claude, room, Day(-365, 10), Day(-365, 11), 2, anna)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        foreach (var gala in new[] { await EventAsync(5, "Draft"), await EventAsync(-5, "Published") })
        {
            await (await claude.PostAsync($"/api/events/{gala}/attendees", Body(new { memberId = anna }))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
            var place = await IdAsync(world.Owner.PostAsync($"/api/events/{gala}/attendees", Body(new { memberId = anna })));
            await (await claude.PutAsync($"/api/events/{gala}/attendees/{place}", Body(new { status = "Cancelled" }))).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        }

        (await world.App.Services.Read(db => db.ClubReservations.Count())).Should().Be(0);
        (await world.App.Services.Read(db => db.ClubEventRegistrations.Select(r => r.Status).ToList())).Should().Equal("Reserved", "Reserved");
        (await BookAsync(world.Owner, room, Day(-365, 10), Day(-365, 11), 2, anna)).StatusCode.Should().Be(HttpStatusCode.OK, "the desk writes down what was");
    }

    [Theory]
    [InlineData(-2, null, """{ "status": "Cancelled" }""", "changed in the app")] // would give the deposit back
    [InlineData(3, "CheckedIn", """{ "status": "Confirmed" }""", "changed in the app")] // would say that nobody came
    [InlineData(3, "Cancelled", """{ "partySize": 4 }""", "Book again instead")] // would look like a change, and hold nothing
    public async Task ABookingThatIsOver_KeptOrCancelledStaysAsItIs(int day, string? state, string change, string why)
    {
        await using var world = await OpenAsync();
        var (library, anna) = (await SpaceAsync(world.Owner, "Library", 8, deposit: 25), await MemberAsync(world.Owner, "Anna"));
        var booking = await IdAsync(BookAsync(world.Owner, library, Day(day, 10), Day(day, 11), 2, anna));
        if (state != null) await AnswerAsync(await world.Owner.PutAsync($"/api/reservations/{booking}", Body(new { status = state })));
        Task<string> StandsAsync() => world.App.Services.Read(db => $"{db.ClubReservations.Single().Status} {db.ClubReservations.Single().Version} {db.ClubCharges.Sum(c => c.Amount)}");
        var before = await StandsAsync();
        var claude = await world.ClaudeForAsync("manager");

        var refused = await claude.PutAsync($"/api/reservations/{booking}", new StringContent(change, System.Text.Encoding.UTF8, "application/json"));

        refused.IsSuccessStatusCode.Should().BeFalse();
        (await refused.Content.ReadAsStringAsync()).Should().Contain(why);
        (await StandsAsync()).Should().Be(before);
    }

    // ── events ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task ASignUpGetsASeatOrAPlaceInTheQueue_AndMayOnlyBeTakenBack()
    {
        await using var world = await OpenAsync();
        var (anna, beat) = (await MemberAsync(world.Owner, "Anna"), await MemberAsync(world.Owner, "Beat"));
        var gala = await IdAsync(world.Owner.PostAsync("/api/events", Body(new { name = "Gala", startAtUtc = Day(5, 18), endAtUtc = Day(5, 21), capacity = 1, memberPrice = 40, status = "Published" })));
        var claude = await world.ClaudeForAsync("front_desk");
        Task<HttpResponseMessage> SetAsync(JsonElement place, string status) => claude.PutAsync($"/api/events/{gala}/attendees/{place.GetProperty("id")}", Body(new { status }));

        var first = await AnswerAsync(await claude.PostAsync($"/api/events/{gala}/attendees", Body(new { memberId = anna })));
        var second = await AnswerAsync(await claude.PostAsync($"/api/events/{gala}/attendees", Body(new { memberId = beat })));

        Fields(first).Should().Be("id name memberId state broughtBy broughtById since waitingPlace reachable");
        (first.GetProperty("state").GetString(), second.GetProperty("state").GetString(), second.GetProperty("waitingPlace").GetInt32()).Should().Be(("Reserved", "Waitlisted", 1));
        foreach (var status in new[] { "CheckedIn", "NoShow", "Reserved", "" })
            await (await SetAsync(second, status)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant", status);
        (await AnswerAsync(await SetAsync(first, "Cancelled"))).GetProperty("state").GetString().Should().Be("Cancelled");
        (await world.App.Services.Read(db => db.ClubEventRegistrations.OrderBy(r => r.Name).Select(r => $"{r.Name}: {r.Status}, {r.CreatedByName}, {r.CancelledByName}").ToList()))
            .Should().Equal("Anna Keller: Cancelled, front_desk@example.com (Claude), front_desk@example.com (Claude)", "Beat Keller: Reserved, front_desk@example.com (Claude), ");
    }

    // ── renewals ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARenewalIsMarkedAsContactedOrAtRisk_AndNeverRenewed()
    {
        await using var world = await OpenAsync();
        var anna = await MemberAsync(world.Owner, "Anna", Now.AddDays(20));
        var claude = await world.ClaudeForAsync("membership_director");
        async Task<JsonElement> CardAsync() => Items(await AnswerAsync(await claude.PostAsync("/api/assistant/look/club", Body(new { what = "renewals" })))).Single();
        async Task<HttpResponseMessage> MarkAsync(string stage, string? note = null)
        {
            var card = await CardAsync();
            return await claude.PostAsync("/api/renewals/stage", Body(new
            {
                memberId = anna, source = card.GetProperty("source"), endsAtUtc = card.GetProperty("endsAtUtc"), stage, note, version = card.GetProperty("version"),
            }));
        }
        var ends = await world.App.Services.Read(db => db.ClubMembers.Single().RenewsAtUtc);
        await AnswerAsync(await world.Owner.PostAsync("/api/renewals/stage", Body(new { memberId = anna, endsAtUtc = (await CardAsync()).GetProperty("endsAtUtc"), stage = "contacted", note = "Wants a discount" })));

        // Who marked it, how they were in touch and that something is written there: all of it stands on the board, and not on the page of the member.
        static string On(JsonElement card) => $"{card.GetProperty("stage")}, by {card.GetProperty("markedBy")}, {card.GetProperty("lastContactIs")}, a remark: {card.GetProperty("remarkWritten")}";
        On(await CardAsync()).Should().Be($"Contacted, by {ClaudeDoor.Owner}, marked as contacted on the board, a remark: True");

        var marked = await AnswerAsync(await MarkAsync("at_risk"));

        Fields(marked).Should().Be("memberId name stage version");
        marked.GetProperty("stage").GetString().Should().Be("At risk");
        On(await CardAsync()).Should().Be("At risk, by membership_director@example.com, marked as contacted on the board, a remark: True");
        (await CardAsync()).GetProperty("markedAt").GetDateTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));
        (await CardAsync()).GetRawText().Should().NotContain("discount");
        foreach (var stage in new[] { "renewed", "lapsed", "auto", "" })
            await (await MarkAsync(stage)).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant", stage);
        await (await MarkAsync("contacted", "Called")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        (await world.App.Services.Read(db => db.ClubRenewals.Select(r => r.Stage + ": " + r.Note).Single())).Should().Be("at_risk: Wants a discount", "Claude is not shown the note, so it leaves it alone");
        (await world.App.Services.Read(db => db.ClubMembers.Single().RenewsAtUtc)).Should().Be(ends);
        var line = await world.App.Services.Read(db => db.AuditEvents.Single(e => e.EntityId == anna && e.Action == "updated"));
        (line.EntityType, line.EntityLabel, line.Summary, line.ActorName).Should().Be(("member", "Anna Keller", "Renewal marked at risk", "membership_director@example.com (Claude)"));
    }

    [Fact]
    public async Task WhoHasRenewedOrLeftIsNotMarked_AndWhoseMembershipEndedIs()
    {
        await using var world = await OpenAsync();
        var (anna, beat, carla) = (await MemberAsync(world.Owner, "Anna", Now.AddDays(20)), await MemberAsync(world.Owner, "Beat", Now.AddDays(30)), await MemberAsync(world.Owner, "Carla", Now.AddDays(-5)));
        var claude = await world.ClaudeForAsync("membership_director");
        var cards = Items(await AnswerAsync(await claude.PostAsync("/api/assistant/look/club", Body(new { what = "renewals", from = Named(-10) })))).ToDictionary(c => c.GetProperty("memberId").GetGuid());
        Task<HttpResponseMessage> MarkAsync(HttpClient person, Guid member, string stage) =>
            person.PostAsync("/api/renewals/stage", Body(new { memberId = member, source = " Membership ", endsAtUtc = cards[member].GetProperty("endsAtUtc"), stage }));
        cards[carla].GetProperty("stage").GetString().Should().Be("Lapsed", "it ended, and nobody renewed it");
        await AnswerAsync(await MarkAsync(world.Owner, anna, "renewed"));
        // The card of a renewed membership stays at its old end, and says the new one.
        var renewed = Items(await AnswerAsync(await claude.PostAsync("/api/assistant/look/club", Body(new { what = "renewals" })))).ToDictionary(c => c.GetProperty("memberId").GetGuid());
        var ends = await world.App.Services.Read(db => db.ClubMembers.Single(m => m.Id == anna).RenewsAtUtc);
        var until = TimeZoneInfo.ConvertTimeFromUtc(ends, LookWorld.Zurich).ToString("yyyy-MM-dd");
        $"{renewed[anna].GetProperty("stage")}, {renewed[anna].GetProperty("ends")}, {renewed[anna].GetProperty("renewedUntil")}, by {renewed[anna].GetProperty("markedBy")}".Should()
            .Be($"Renewed, {cards[anna].GetProperty("ends")}, {until}, by {ClaudeDoor.Owner}");
        // Renewed again: the earlier card keeps the end that it was renewed to.
        await world.App.ChangeAsync(db => { var her = db.ClubMembers.Single(m => m.Id == anna); her.RenewsAtUtc = her.RenewsAtUtc.AddYears(1); });
        var twice = Items(await AnswerAsync(await claude.PostAsync("/api/assistant/look/club", Body(new { what = "renewals" })))).First(c => c.GetProperty("memberId").GetGuid() == anna);
        twice.GetProperty("renewedUntil").GetString().Should().Be(until, "that is what this card was renewed to");
        await world.App.ChangeAsync(db => db.ClubMembers.Single(m => m.Id == anna).RenewsAtUtc = ends);
        foreach (var name in new[] { "renewedUntil", "markedBy", "markedAt", "lastContactIs" }) renewed[beat].TryGetProperty(name, out var none).Should().Be(none.ValueKind == JsonValueKind.Null, name);
        await world.App.ChangeAsync(db => db.ClubMembers.Single(m => m.Id == beat).Status = "Resigned");

        foreach (var member in new[] { anna, beat })
            await (await MarkAsync(claude, member, "contacted")).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        (await AnswerAsync(await MarkAsync(claude, carla, "contacted"))).GetProperty("stage").GetString().Should().Be("Contacted");

        // Whoever marked her as contacted is not who renewed her: that was done on her own page, and nobody is named for it.
        await world.App.ChangeAsync(db => { var her = db.ClubMembers.Single(m => m.Id == carla); her.RenewsAtUtc = her.RenewsAtUtc.AddYears(1); });
        var moved = Items(await AnswerAsync(await claude.PostAsync("/api/assistant/look/club", Body(new { what = "renewals", from = Named(-10) })))).Single(c => c.GetProperty("memberId").GetGuid() == carla);
        (moved.GetProperty("stage").GetString(), moved.TryGetProperty("markedBy", out var by) && by.ValueKind != JsonValueKind.Null, moved.GetProperty("renewedUntil").GetString()!.CompareTo(moved.GetProperty("ends").GetString()) > 0).Should().Be(("Renewed", false, true));
        (moved.GetProperty("setByHand").GetBoolean(), renewed[anna].GetProperty("setByHand").GetBoolean()).Should().Be((false, true), "nobody marked Carla as renewed");

        (await world.App.Services.Read(db => db.ClubRenewals.OrderBy(r => r.Stage).Select(r => $"{r.Stage} by {r.StageSetByName}").ToList())).Should().Equal("contacted by membership_director@example.com", $"renewed by {ClaudeDoor.Owner}");
        (await world.App.Services.Read(db => db.AuditEvents.Where(e => e.Action == "updated" && e.Summary.StartsWith("Renewal")).Select(e => e.EntityLabel + ": " + e.Summary).ToList())).Should().Equal("Carla Keller: Renewal marked contacted");
    }

    [Fact]
    public async Task TheAppsOwnAnswersStayAsTheyWere()
    {
        await using var world = await OpenAsync();
        var (library, anna) = (await SpaceAsync(world.Owner, "Library", 8, deposit: 25), await MemberAsync(world.Owner, "Anna", Now.AddDays(20)));

        var booked = await AnswerAsync(await BookAsync(world.Owner, library, Day(3, 10), Day(3, 12), 4, anna));
        booked.GetProperty("depositState").GetString().Should().Be("charged");
        booked.GetProperty("notes").GetString().Should().NotBeEmpty();
        await AnswerAsync(await world.Owner.PutAsync($"/api/reservations/{booked.GetProperty("id")}", Body(new { status = "CheckedIn", notes = "On time" })));
        (await world.App.Services.Read(db => db.AuditEvents.Count(e => e.EntityId == anna && e.Action == "updated"))).Should().Be(0);
    }
}
