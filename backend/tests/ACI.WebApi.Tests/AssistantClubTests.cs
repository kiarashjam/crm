using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.LookWorld;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What Claude looks up about the club: the pages' own answers, shorter, without what is closed to it. Above
/// all, a time it calls free can be booked, and one it leaves out cannot.
/// </summary>
public class AssistantClubTests
{
    private static async Task<JsonElement> LookAsync(HttpClient person, object question) => await AnswerAsync(await person.PostAsync("/api/assistant/look/club", Body(question)));

    private static List<string?> Names(JsonElement answer, string name = "name") => Items(answer).Select(i => i.GetProperty(name).GetString()).ToList();

    private static string Groups(JsonElement answer) =>
        string.Join(", ", answer.GetProperty("groups").EnumerateArray().Select(g => $"{g.GetProperty("key")} {g.GetProperty("count")}"));

    // ── free ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryTimeItCallsFreeCanBeBooked_AndATimeItLeavesOutIsRefused()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var spaces = new Dictionary<string, Guid>
        {
            ["one at a time"] = await SpaceAsync(owner, "Boardroom", 10),
            ["shared"] = await SpaceAsync(owner, "Terrace", 12, "Shared"),
            ["shared, with a private event"] = await SpaceAsync(owner, "Salon", 30, "Shared"),
        };
        DateTime At(double hour) => Day(3, hour);
        // One after the other without a gap, and at an odd minute.
        await AnswerAsync(await BookAsync(owner, spaces["one at a time"], At(9), At(11), 4));
        await AnswerAsync(await BookAsync(owner, spaces["one at a time"], At(11), At(11.75), 2, status: "Pending"));
        await AnswerAsync(await BookAsync(owner, spaces["one at a time"], At(14).AddMinutes(7), At(15).AddMinutes(52), 2));
        // Tables that fill the terrace only where they overlap.
        await AnswerAsync(await BookAsync(owner, spaces["shared"], At(10), At(14), 6));
        await AnswerAsync(await BookAsync(owner, spaces["shared"], At(12), At(16), 4));
        await AnswerAsync(await BookAsync(owner, spaces["shared"], At(15), At(18), 5));
        // Fewer people than the room holds, and still it is theirs alone; and one that was cancelled is in nobody's way.
        await app.ChangeAsync(db =>
        {
            foreach (var (from, status) in new[] { (10, ReservationStatuses.Confirmed), (15, ReservationStatuses.Cancelled) })
                db.ClubReservations.Add(new ClubReservation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, ResourceId = spaces["shared, with a private event"], ResourceName = "Salon", MemberName = "Wedding", PrivateEventId = Guid.NewGuid(),
                    PartySize = 5, StartAtUtc = At(from), EndAtUtc = At(from + 3), Status = status, CreatedAtUtc = Now, UpdatedAtUtc = Now,
                });
        });

        async Task<bool> CanBeBookedAsync(Guid space, DateTime start, DateTime end, int people)
        {
            var booked = await BookAsync(owner, space, start, end, people);
            if (booked.StatusCode == HttpStatusCode.Conflict) return false;
            await AnswerAsync(await owner.PutAsync($"/api/reservations/{(await AnswerAsync(booked)).GetProperty("id")}", Body(new { status = "Cancelled" })));
            return true;
        }

        foreach (var (people, minutes) in new[] { (1, 60), (3, 45), (8, 120) })
        {
            var free = Items(await LookAsync(owner, new { what = "free", from = At(8), to = At(20), people, minutes, take = 100 }))
                .Select(f => (Space: f.GetProperty("spaceId").GetGuid(), From: f.GetProperty("from").GetDateTime(), To: f.GetProperty("to").GetDateTime())).ToList();
            free.Should().OnlyContain(f => f.To - f.From >= TimeSpan.FromMinutes(minutes));

            foreach (var (which, space) in spaces)
            {
                for (var start = At(8); start.AddMinutes(minutes) <= At(20); start = start.AddMinutes(20))
                {
                    var end = start.AddMinutes(minutes);
                    var offered = free.Any(f => f.Space == space && f.From <= start && f.To >= end);
                    (await CanBeBookedAsync(space, start, end, people)).Should().Be(offered, $"{which}, {people} people, {start:HH:mm} to {end:HH:mm}");
                }
                foreach (var (_, from, to) in free.Where(f => f.Space == space))
                {
                    (await CanBeBookedAsync(space, from, to, people)).Should().BeTrue("the whole time was called free");
                    if (from > At(8)) (await CanBeBookedAsync(space, from.AddMinutes(-1), to, people)).Should().BeFalse("it is not free any earlier");
                    if (to < At(20)) (await CanBeBookedAsync(space, from, to.AddMinutes(1), people)).Should().BeFalse("it is not free any longer");
                }
            }
        }
    }

    [Fact]
    public async Task ASpaceWithNoFreeTimeSaysWhy_InTheWordsABookingIsRefusedWith()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        var full = await SpaceAsync(owner, "Boardroom", 10);
        await SpaceAsync(owner, "Closed room", 10, active: false);
        await SpaceAsync(owner, "Cabin", 2);
        await SpaceAsync(owner, "Library", 8, deposit: 25);
        await AnswerAsync(await BookAsync(owner, full, Day(2), Day(3), 3));

        var answer = await LookAsync(owner, new { what = "free", day = Named(2), people = 4 });

        Names(answer, "space").Should().Equal("Library");
        Items(answer)[0].GetProperty("deposit").GetDecimal().Should().Be(25, "whoever books has to hear it first");
        var reasons = answer.GetProperty("notFree").EnumerateArray().ToDictionary(s => s.GetProperty("space").GetString()!, s => (Id: s.GetProperty("spaceId").GetGuid(), Why: s.GetProperty("why").GetString()));
        reasons.Keys.Should().BeEquivalentTo("Boardroom", "Closed room", "Cabin");
        foreach (var (space, why) in reasons.Values)
        {
            var refused = await BookAsync(owner, space, Day(2), Day(3), 4);
            refused.StatusCode.Should().Be(HttpStatusCode.Conflict);
            JsonDocument.Parse(await refused.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString().Should().Be(why);
        }
    }

    [Fact]
    public async Task ATimeThatIsOverIsNotFree()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        await SpaceAsync(owner, "Boardroom", 10);

        // Yesterday until tomorrow: free from now on.
        var free = Items(await LookAsync(owner, new { what = "free", from = Named(-1), to = Named(1) })).Single();

        free.GetProperty("from").GetDateTime().Should().BeAfter(Now).And.BeBefore(DateTime.UtcNow.AddMinutes(2));
        free.GetProperty("to").GetDateTime().Should().Be(Day(2), "the last day counts whole");
        await (await owner.PostAsync("/api/assistant/look/club", Body(new { what = "free", day = Named(-1) }))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
    }

    // ── events ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnEventTellsWhoComes_WhoWaits_AndWhatTheInvitedSaid()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var members = new Dictionary<string, Guid>();
        foreach (var name in new[] { "Anna", "Beat", "Carla", "Dora", "Emil", "Fritz" }) members[name] = await MemberAsync(owner, name);
        var id = await IdAsync(owner.PostAsync("/api/events", Body(new
        {
            name = "Concert", startAtUtc = Day(5, 18), endAtUtc = Day(5, 21), capacity = 3, memberPrice = 40, guestPrice = 60, status = "Published",
        })));
        async Task<Guid> JoinAsync(object who) => await IdAsync(owner.PostAsync($"/api/events/{id}/attendees", Body(who)));
        Task CancelAsync(Guid place) => owner.PutAsync($"/api/events/{id}/attendees/{place}", Body(new { status = "Cancelled", reason = "a private matter" }));
        await JoinAsync(new { memberId = members["Anna"] });
        await JoinAsync(new { memberName = "Gast", email = "gast@example.com", hostMemberId = members["Anna"], ticketTier = "Guest" });
        // Gave the place back and took another; gave it back and was invited; gave it back.
        await CancelAsync(await JoinAsync(new { memberId = members["Beat"] }));
        await JoinAsync(new { memberId = members["Beat"] });
        await CancelAsync(await JoinAsync(new { memberId = members["Dora"] }));
        await CancelAsync(await JoinAsync(new { memberId = members["Fritz"] }));
        await JoinAsync(new { memberId = members["Carla"] });
        await app.ChangeAsync(db =>
        {
            foreach (var (name, said) in new[] { ("Carla", "coming"), ("Dora", "declined"), ("Emil", "none") })
                db.ClubEventInvitations.Add(new ClubEventInvitation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, EventId = id, MemberId = members[name], MemberName = $"{name} Keller", Email = $"{name}@example.com",
                    TokenHash = name, Answer = said, InvitedAtUtc = Now, UpdatedAtUtc = Now,
                });
        });

        var answer = await LookAsync(owner, new { what = "event", id });

        Items(answer).Select(p => $"{p.GetProperty("name")}: {p.GetProperty("state")}").Should().Equal(
            "Anna Keller: Reserved", "Beat Keller: Reserved", "Gast: Reserved", "Carla Keller: Waitlisted", "Dora Keller: Declined", "Emil Keller: No answer", "Fritz Keller: Cancelled");
        Groups(answer).Should().Be("Reserved 3, Cancelled 1, Declined 1, No answer 1, Waitlisted 1");
        Items(answer)[2].GetProperty("broughtBy").GetString().Should().Be("Anna Keller");
        Items(answer)[3].GetProperty("waitingPlace").GetInt32().Should().Be(1);
        answer.GetProperty("invited").GetInt32().Should().Be(3);
        var ev = answer.GetProperty("event");
        (ev.GetProperty("seats").GetInt32(), ev.GetProperty("taken").GetInt32(), ev.GetProperty("seatsLeft").GetInt32(), ev.GetProperty("waiting").GetInt32()).Should().Be((3, 3, 0, 1));
        answer.GetProperty("expected").GetDecimal().Should().BeInRange(0.1m, 3);
        Names(await LookAsync(owner, new { what = "event", id, state = "no answer" })).Should().Equal("Emil Keller");
        Names(await LookAsync(owner, new { what = "event", id, take = 3, page = 2 })).Should().Equal("Carla Keller", "Dora Keller", "Emil Keller");
    }

    [Fact]
    public async Task EventsAreThoseOfTheTimeAsked_OfAnyState_AndDraftsSayThatTheyAre()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        Task<Guid> EventAsync(string name, double startHours, double endHours, string status = "Published") => IdAsync(owner.PostAsync("/api/events", Body(new
        {
            name, startAtUtc = Day(0, startHours), endAtUtc = Day(0, endHours), capacity = 0, status,
        })));
        await EventAsync("Last week", -7 * 24, -7 * 24 + 2);
        await EventAsync("Since yesterday", -4, 30);
        // Half past midnight in Zurich is still the day before in UTC.
        await EventAsync("In four days, just after midnight", 4 * 24 + 0.5, 4 * 24 + 2);
        await EventAsync("In three days", 3 * 24 + 18, 3 * 24 + 21, "Draft");

        Names(await LookAsync(owner, new { what = "events" })).Should().Equal("Since yesterday", "In three days", "In four days, just after midnight");
        Names(await LookAsync(owner, new { what = "events", from = Named(3), to = Named(3) })).Should().Equal("In three days");
        Names(await LookAsync(owner, new { what = "events", from = Named(4), to = Named(4) })).Should().Equal("In four days, just after midnight");
        Names(await LookAsync(owner, new { what = "events", to = Named(30), state = "draft" })).Should().Equal("In three days");
        Names(await LookAsync(owner, new { what = "events", from = Named(-10), to = Named(-1) })).Should().Equal("Last week", "Since yesterday");
    }

    // ── bookings ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task BookingsAreCountedWhole_AndNoPageSkipsOrRepeatsOne()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var (court, room) = (await SpaceAsync(owner, "Court", 4), await SpaceAsync(owner, "Boardroom", 10, "Shared"));
        var anna = await MemberAsync(owner, "Anna");
        // All at the same moment, so only the tie-breaker orders them.
        for (var i = 0; i < 7; i++) await AnswerAsync(await BookAsync(owner, room, Day(1, 10), Day(1, 11), status: i < 2 ? "Pending" : "Confirmed"));
        await AnswerAsync(await BookAsync(owner, court, Day(1, 9), Day(1, 10), 2, anna));
        await AnswerAsync(await BookAsync(owner, court, Day(2, 9), Day(2, 10), 2, anna));
        await AnswerAsync(await BookAsync(owner, court, Day(-2, 9), Day(-2, 10), 2, anna));

        var tomorrow = await LookAsync(owner, new { what = "bookings", from = Named(1), to = Named(1), take = 3 });
        tomorrow.GetProperty("total").GetInt32().Should().Be(8);
        Groups(tomorrow).Should().Be("Confirmed 6, Pending 2");
        var pages = new List<Guid>();
        for (var page = 1; page <= 4; page++)
            pages.AddRange(Items(await LookAsync(owner, new { what = "bookings", from = Named(1), to = Named(1), take = 3, page })).Select(b => b.GetProperty("id").GetGuid()));
        pages.Should().HaveCount(8).And.OnlyHaveUniqueItems();

        (await LookAsync(owner, new { what = "bookings" })).GetProperty("total").GetInt32().Should().Be(9, "left out, it starts today");
        (await LookAsync(owner, new { what = "bookings", member = anna })).GetProperty("total").GetInt32().Should().Be(2);
        (await LookAsync(owner, new { what = "bookings", member = anna, from = Named(-30) })).GetProperty("total").GetInt32().Should().Be(3);
        (await LookAsync(owner, new { what = "bookings", space = "BOARDROOM", state = "pending" })).GetProperty("total").GetInt32().Should().Be(2);
        (await LookAsync(owner, new { what = "bookings", space = court })).GetProperty("total").GetInt32().Should().Be(2);
        var first = Items(tomorrow)[0];
        first.GetProperty("madeBy").GetString().Should().Be("owner@example.com");
        await AnswerAsync(await owner.PutAsync($"/api/reservations/{first.GetProperty("id")}", Body(new { status = "Cancelled", version = first.GetProperty("version") })));
    }

    // ── renewals ─────────────────────────────────────────────────────────────

    [Fact]
    public async Task RenewalsAreTheBoards_EachInItsStage()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        var soon = await MemberAsync(owner, "Anna", Now.AddDays(10));
        await MemberAsync(owner, "Beat", Now.AddDays(40));
        await MemberAsync(owner, "Carla", Now.AddDays(90));
        await MemberAsync(owner, "Dora", Now.AddDays(-5));
        var card = Items(await LookAsync(owner, new { what = "renewals" })).First();
        await AnswerAsync(await owner.PostAsync("/api/renewals/stage", Body(new
        {
            memberId = soon, endsAtUtc = card.GetProperty("endsAtUtc").GetString(), stage = "at_risk", note = "wants a discount", version = card.GetProperty("version"),
        })));

        var next = await LookAsync(owner, new { what = "renewals" });
        Items(next).Select(r => $"{r.GetProperty("name")}: {r.GetProperty("stage")}").Should().Equal("Anna Keller: At risk", "Beat Keller: Upcoming");
        Names(await LookAsync(owner, new { what = "renewals", stage = "At risk" })).Should().Equal("Anna Keller");
        Names(await LookAsync(owner, new { what = "renewals", from = Named(80), to = Named(100) })).Should().Equal("Carla Keller");
        var over = Items(await LookAsync(owner, new { what = "renewals", from = Named(-10), to = Named(-1) })).Single();
        (over.GetProperty("name").GetString(), over.GetProperty("ends").GetString()).Should().Be(("Dora Keller", Named(-5)));
        var board = await AnswerAsync(await owner.GetAsync("/api/renewals?days=60&pastDays=0"));
        board.GetProperty("columns").EnumerateArray().Where(c => c.GetProperty("stage").GetString() == over.GetProperty("stage").GetString()!.ToLowerInvariant())
            .Should().ContainSingle("the words are the board's own");
        await (await owner.PostAsync("/api/assistant/look/club", Body(new { what = "renewals", to = Named(500) }))).ShouldSayAsync(HttpStatusCode.BadRequest, "365 days");
    }

    // ── what is asked, by whom, and what never comes back ────────────────────

    [Theory]
    [InlineData("""{ "what": "parties" }""", "unknown_choice", "Renewals")]
    [InlineData("""{ }""", "unknown_choice", "Renewals")]
    [InlineData("""{ "what": "events", "state": "hot" }""", "unknown_choice", "Draft, Published, Cancelled, Completed")]
    [InlineData("""{ "what": "bookings", "state": "gone" }""", "unknown_choice", "Checked in")]
    [InlineData("""{ "what": "bookings", "space": "Moon" }""", "unknown_choice", "There is: Boardroom.")]
    [InlineData("""{ "what": "free", "space": "Moon" }""", "unknown_choice", "There is: Boardroom.")]
    [InlineData("""{ "what": "renewals", "stage": "hot" }""", "unknown_choice", "At risk")]
    [InlineData("""{ "what": "event" }""", "invalid", "which event")]
    [InlineData("""{ "what": "renewals", "state": "Upcoming" }""", "invalid", "does not take \"state\"")]
    [InlineData("""{ "what": "events", "space": "Boardroom" }""", "invalid", "does not take \"space\"")]
    [InlineData("""{ "what": "events", "from": "friday" }""", "invalid", "\"from\" is a day")]
    [InlineData("""{ "what": "bookings", "to": "2026-12-27T18:00:00" }""", "invalid", "with its zone")]
    [InlineData("""{ "what": "events", "from": "2026-12-27", "to": "2026-12-26" }""", "invalid", "ends before it starts")]
    [InlineData("""{ "what": "free", "from": "9999-12-31T23:59:59Z" }""", "invalid", "\"from\" is a day")]
    [InlineData("""{ "what": "free", "minutes": 0 }""", "invalid", "\"minutes\"")]
    [InlineData("""{ "what": "free", "people": 0 }""", "invalid", "from 1 to")]
    [InlineData("""{ "what": "free", "from": "2090-01-01", "to": "2090-02-01" }""", "invalid", "14 days")]
    [InlineData("""{ "what": "free", "day": "2090-01-01", "to": "2090-01-02" }""", "invalid", "not both")]
    public async Task WhatItDoesNotKnowIsRefused_NeverLeftOut(string question, string errorType, string says)
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        await SpaceAsync(owner, "Boardroom", 10);

        var refused = await owner.PostAsync("/api/assistant/look/club", new StringContent(question, System.Text.Encoding.UTF8, "application/json"));

        await refused.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, errorType);
        await refused.ShouldSayAsync(HttpStatusCode.BadRequest, says);
    }

    [Fact]
    public async Task AFilterNobodyKnows_ASpaceOrMemberThatIsNotThere_AndAnEventOfAnotherClub_AreRefused()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        var id = await IdAsync(owner.PostAsync("/api/events", Body(new { name = "Concert", startAtUtc = Day(5, 18), endAtUtc = Day(5, 21), status = "Published" })));
        var (stranger, strangerId) = await SignInAsync(app, "stranger@example.com");
        stranger.In(await CreateAsync(app, strangerId, "Hill Club"));

        (await owner.PostAsync("/api/assistant/look/club", Body(new { what = "events", colour = "red" }))).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        await (await owner.PostAsync("/api/assistant/look/club", Body(new { what = "bookings", member = Guid.NewGuid() }))).ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found");
        await (await stranger.PostAsync("/api/assistant/look/club", Body(new { what = "event", id }))).ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found");
        (await LookAsync(stranger, new { what = "events" })).GetProperty("total").GetInt32().Should().Be(0);
        (await LookAsync(owner, new { what = "events" })).GetProperty("total").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task AnyoneInTheClubMayAsk_WhileTheClubIsOn()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        await SpaceAsync(owner, "Boardroom", 10);
        var reader = await ColleagueAsync(app, owner, club, "read_only");

        Names(await LookAsync(reader, new { what = "spaces" })).Should().Equal("Boardroom");

        await app.ChangeAsync(db => db.Organizations.Single(o => o.Id == club).ClubModuleOff = true);
        (await reader.PostAsync("/api/assistant/look/club", Body(new { what = "spaces" }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await app.CreateClient().PostAsync("/api/assistant/look/club", Body(new { what = "spaces" }))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
