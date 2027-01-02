using System.Net;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Common;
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

    /// <summary>A booking of any day, as the front desk marked it.</summary>
    private static ClubReservation Booked(Guid club, Guid member, string space, DateTime start, string status = ReservationStatuses.Completed) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = club, MemberId = member, MemberName = "Keller", ResourceId = Guid.NewGuid(), ResourceName = space,
        PartySize = 2, StartAtUtc = start, EndAtUtc = start.AddHours(2), Status = status, CreatedAtUtc = Now, UpdatedAtUtc = Now,
    };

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

    [Fact]
    public async Task AFreeTimeSaysWhoLeavesBefore_AndWhoComesAfter_AlsoRightAtTheEndsOfTheTimeAsked()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        var room = await SpaceAsync(owner, "Boardroom", 10);
        await AnswerAsync(await BookAsync(owner, room, Day(2, 9), Day(2, 12), 4, await MemberAsync(owner, "Anna")));
        await AnswerAsync(await BookAsync(owner, room, Day(2, 16), Day(2, 18), 2, await MemberAsync(owner, "Beat"), "Pending"));
        async Task<List<string>> FreeAsync(object asked) => Items(await LookAsync(owner, asked)).Select(f => $"{Held(f, "before")} | {Hour(f, "from")} to {Hour(f, "to")} | {Held(f, "after")}").ToList();
        static int Hour(JsonElement free, string end) => TimeZoneInfo.ConvertTimeFromUtc(free.GetProperty(end).GetDateTime(), Zurich).Hour;
        static string Held(JsonElement free, string when) => string.Join(", ", free.GetProperty(when).EnumerateArray().Select(b => $"{b.GetProperty("name")} ({b.GetProperty("people")}, {b.GetProperty("state")})"));

        (await FreeAsync(new { what = "free", day = Named(2) })).Should().Equal(" | 0 to 9 | Anna Keller (4, Confirmed)", "Anna Keller (4, Confirmed) | 12 to 16 | Beat Keller (2, Pending)", "Beat Keller (2, Pending) | 18 to 0 | ");
        (await FreeAsync(new { what = "free", from = Day(2, 12), to = Day(2, 16) })).Should().Equal("Anna Keller (4, Confirmed) | 12 to 16 | Beat Keller (2, Pending)");
        (await FreeAsync(new { what = "free", from = Day(2, 13), to = Day(2, 15) })).Should().Equal([" | 13 to 15 | "], "it is free beyond that too");
    }

    [Fact]
    public async Task ASpaceThatSeveralShareSaysHowManyAreThereAtItsBusiestMoment_AndNamesOnlyWhoMakesItFull()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        var terrace = await SpaceAsync(owner, "Lake terrace", 40, "Shared");
        await SpaceAsync(owner, "Boardroom", 10);
        foreach (var (from, to, people) in new[] { (18, 21, 6), (19, 22, 8), (19.5, 20, 4), (21, 23, 30) })
            await AnswerAsync(await BookAsync(owner, terrace, Day(2, from), Day(2, to), people));
        async Task<List<string>> FreeAsync(object asked) => Items(await LookAsync(owner, asked)).Select(f =>
            $"{f.GetProperty("space")} {f.GetProperty("holds")}: {f.GetProperty("taken")} there, {f.GetProperty("seatsLeft")} left, then {string.Join(", ", f.GetProperty("after").EnumerateArray().Select(b => b.GetProperty("people")))}").ToList();

        (await FreeAsync(new { what = "free", from = Day(2, 19), to = Day(2, 21), people = 2 })).Should().BeEquivalentTo("Lake terrace 40: 18 there, 22 left, then ", "Boardroom 10:  there,  left, then ");
        (await FreeAsync(new { what = "free", from = Day(2, 19), to = Day(2, 21), people = 10, space = "terrace" })).Should().Equal(["Lake terrace 40: 18 there, 22 left, then 30"], "from nine on ten more do not fit");
        Items(await LookAsync(owner, new { what = "free", day = Named(2), people = 20, space = "terrace" })).Should().HaveCount(2, "until nine, and from eleven on");
    }

    [Theory]
    [InlineData("terrace", "Lake terrace")]
    [InlineData("the lake", "Lake room, Lake terrace")]
    [InlineData("COURT", "Padel court, Tennis court")]
    [InlineData("tenis court", "Tennis court")]
    [InlineData("salon", "Salon")]
    public async Task ASpaceIsFoundByAPartOfItsName_AndByItsWholeNameAlone(string asked, string found)
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        foreach (var name in new[] { "Lake terrace", "Lake room", "Tennis court", "Padel court", "Salon", "Salon des Voiles" }) await SpaceAsync(owner, name, 10);

        Names(await LookAsync(owner, new { what = "free", day = Named(1), space = asked }), "space").Order().Should().Equal(found.Split(", "));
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
        // Said yes to the invitation, and gave the place back.
        members["Gila"] = await MemberAsync(owner, "Gila");
        await CancelAsync(await JoinAsync(new { memberId = members["Gila"] }));
        // Neither answered the invitation. The club put both on the list, and gave their places back: Hugo's after he was invited, Ida's before.
        foreach (var name in new[] { "Hugo", "Ida" }) await CancelAsync(await JoinAsync(new { memberId = members[name] = await MemberAsync(owner, name) }));
        await app.ChangeAsync(db =>
        {
            foreach (var place in db.ClubEventRegistrations.Where(r => r.Status == "Cancelled")) place.CancelledAtUtc = Day(-1, place.MemberId == members["Fritz"] ? 9 : 10);
            foreach (var (name, said) in new[] { ("Carla", "coming"), ("Dora", "declined"), ("Emil", "none"), ("Gila", "coming"), ("Hugo", "none"), ("Ida", "none") })
                db.ClubEventInvitations.Add(new ClubEventInvitation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, EventId = id, MemberId = members[name], MemberName = $"{name} Keller", Email = $"{name}@example.com",
                    TokenHash = name, Answer = said, InvitedAtUtc = name == "Hugo" ? Day(-2) : Now, UpdatedAtUtc = Now,
                });
        });

        var answer = await LookAsync(owner, new { what = "event", id });

        Items(answer).Select(p => $"{p.GetProperty("name")}: {p.GetProperty("state")}").Should().Equal(
            "Anna Keller: Reserved", "Beat Keller: Reserved", "Gast: Reserved", "Carla Keller: Waitlisted", "Dora Keller: Declined", "Emil Keller: No answer", "Ida Keller: No answer", "Fritz Keller: Cancelled", "Gila Keller: Cancelled", "Hugo Keller: Cancelled");
        Groups(answer).Should().Be("Cancelled 3, Reserved 3, No answer 2, Declined 1, Waitlisted 1");
        // When a place was given back and who entered it is said of those who are not coming, and never of Beat, who took another one.
        Items(answer).Where(p => p.TryGetProperty("cancelledAt", out _)).Select(p => $"{p.GetProperty("name")}: {p.GetProperty("cancelledAt").GetDateTime() == Day(-1, p.GetProperty("memberId").GetGuid() == members["Fritz"] ? 9 : 10)}, {p.GetProperty("cancelledBy")}")
            .Should().Equal($"Fritz Keller: True, {ClaudeDoor.Owner}", $"Gila Keller: True, {ClaudeDoor.Owner}", $"Hugo Keller: True, {ClaudeDoor.Owner}");
        answer.GetRawText().Should().NotContain("private matter");
        (Items(answer)[2].GetProperty("broughtBy").GetString(), Items(answer)[2].GetProperty("broughtById").GetGuid()).Should().Be(("Anna Keller", members["Anna"]));
        Items(answer).Select(p => p.GetProperty("reachable").ValueKind).Distinct().Should().Equal(JsonValueKind.Null, JsonValueKind.True);
        // The colleague who entered it signs in under an address, which is their name in this workspace.
        answer.GetRawText().Replace(ClaudeDoor.Owner, "").Should().NotContain("@", "that the event's page says how to write to a guest is said, and not how");
        Items(answer)[3].GetProperty("waitingPlace").GetInt32().Should().Be(1);
        answer.GetProperty("invited").GetInt32().Should().Be(6);
        answer.GetProperty("tellsThem").GetBoolean().Should().BeFalse("this server has no mail server, so whoever gets a seat hears nothing of it");
        var ev = answer.GetProperty("event");
        (ev.GetProperty("seats").GetInt32(), ev.GetProperty("taken").GetInt32(), ev.GetProperty("seatsLeft").GetInt32(), ev.GetProperty("waiting").GetInt32()).Should().Be((3, 3, 0, 1));
        answer.GetProperty("expected").GetDecimal().Should().BeInRange(0.1m, 3);
        Names(await LookAsync(owner, new { what = "event", id, state = "no answer" })).Should().Equal("Emil Keller", "Ida Keller");
        Names(await LookAsync(owner, new { what = "event", id, take = 3, page = 2 })).Should().Equal("Carla Keller", "Dora Keller", "Emil Keller");

        await app.ChangeAsync(db => { var concert = db.ClubEvents.Single(); (concert.StartAtUtc, concert.EndAtUtc) = (Day(-5, 18), Day(-5, 21)); });
        (await LookAsync(owner, new { what = "event", id })).GetProperty("expected").ValueKind.Should().Be(JsonValueKind.Null, "nobody is expected at what is over");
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
        foreach (var (preset, may) in new[] { ("front_desk", true), ("read_only", false) })
            (await LookAsync(await ColleagueAsync(app, owner, club, preset), new { what = "bookings" })).GetProperty("mayChange").GetBoolean().Should().Be(may, preset);
    }

    [Fact]
    public async Task WhichBookingsWereCancelledIsAskedByTheDayOfThat_WithWhenAndByWhom()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var (court, salon) = (await SpaceAsync(owner, "Court", 4), await SpaceAsync(owner, "Salon", 80));
        var anna = await MemberAsync(owner, "Anna");
        // Called off today: one of tomorrow, by a colleague, and one of next month, by the owner. The third is from before names were kept, and the last one stands.
        var (tomorrow, later, older) = (await IdAsync(BookAsync(owner, court, Day(1, 9), Day(1, 10), 2, anna)), await IdAsync(BookAsync(owner, salon, Day(30, 9), Day(30, 10), 5)), await IdAsync(BookAsync(owner, court, Day(2, 9), Day(2, 10))));
        await AnswerAsync(await BookAsync(owner, court, Day(3, 9), Day(3, 10)));
        var desk = await ColleagueAsync(app, owner, club, "front_desk");
        foreach (var (who, booking) in new[] { (desk, tomorrow), (owner, later), (owner, older) }) await AnswerAsync(await who.PutAsync($"/api/reservations/{booking}", Body(new { status = "Cancelled" })));
        await app.ChangeAsync(db =>
        {
            var (first, last) = (db.ClubReservations.Single(b => b.Id == older), db.ClubReservations.Single(b => b.Id == later));
            (first.CancelledAtUtc, first.CancelledByName) = (Now.AddDays(-9), null);
            // Moments apart: the last one that was cancelled comes first.
            last.CancelledAtUtc = db.ClubReservations.Single(b => b.Id == tomorrow).CancelledAtUtc!.Value.AddMilliseconds(-5);
        });
        // The space that a private event gives back was booked by nobody.
        var dinner = await IdAsync(owner.PostAsync("/api/private-events", Body(new
        {
            title = "Dinner", contactId = await IdAsync(owner.PostAsync("/api/contacts", Body(new { name = "Nora Moser", email = "nora@example.com" }))), startAtUtc = Day(4, 18), endAtUtc = Day(4, 23), guestCount = 40, resourceIds = new[] { salon },
        })));
        await AnswerAsync(await owner.PostAsync($"/api/private-events/{dinner}/cancel", Body(new { reason = "They moved" })));
        async Task<List<Guid>> CancelledAsync(object question) => Items(await LookAsync(owner, question)).Select(b => b.GetProperty("id").GetGuid()).ToList();

        var today = await LookAsync(owner, new { what = "bookings", cancelled = true, from = Named(0), to = Named(0) });

        Items(today).Select(b => (b.GetProperty("id").GetGuid(), b.GetProperty("cancelledBy").GetString())).Should().Equal((tomorrow, "front_desk@example.com"), (later, "owner@example.com"));
        Items(today)[0].GetProperty("cancelledAt").GetDateTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(5));
        (today.GetProperty("total").GetInt32(), today.GetProperty("days").ValueKind).Should().Be((2, JsonValueKind.Null));
        (await CancelledAsync(new { what = "bookings", cancelled = true, from = Named(-9), to = Named(-9) })).Should().Equal(older);
        (await CancelledAsync(new { what = "bookings", cancelled = true, state = "cancelled", from = Named(-30), space = "court" })).Should().Equal(tomorrow, older);
        (await CancelledAsync(new { what = "bookings", cancelled = true, member = anna })).Should().Equal(tomorrow);
        // By the days they were for, as before: each says it too, and one that stands has nothing to say.
        var court3 = Items(await LookAsync(owner, new { what = "bookings", from = Named(1), to = Named(3), space = "court" }));
        court3.Select(b => (b.GetProperty("state").GetString(), b.GetProperty("cancelledAt").ValueKind == JsonValueKind.Null, b.GetProperty("cancelledBy").GetString()))
            .Should().Equal(("Cancelled", false, "front_desk@example.com"), ("Cancelled", false, null), ("Confirmed", true, null));
        var facts = (await AnswerAsync(await owner.GetAsync($"/api/assistant/look/record/booking/{tomorrow}"))).GetProperty("facts");
        (facts.GetProperty("cancelled").GetString(), facts.GetProperty("cancelledBy").GetString()).Should().Be((Named(0), "front_desk@example.com"));
    }

    [Fact]
    public async Task TheBookingsOfAMonthAreAddedUpByDay_MealsApart_WithTheEventsBesideThem()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        var (dining, court, salon) = (await SpaceAsync(owner, "Dining room", 60, "Shared"), await SpaceAsync(owner, "Court", 4), await SpaceAsync(owner, "Salon", 80));
        await app.ChangeAsync(db => (db.ClubResources.Single(s => s.Id == dining).Kind, db.ClubResources.Single(s => s.Id == court).Kind) = ("Dining", "Court"));
        var anna = await MemberAsync(owner, "Anna");
        foreach (var (day, hour, people, status) in new[] { (1, 8, 2, "Confirmed"), (1, 11, 5, "Confirmed"), (1, 15.5, 1, "Pending"), (1, 16, 4, "Confirmed"), (1, 20, 7, "Cancelled"), (1, 21, 9, "NoShow"), (2, 23, 3, "Pending") })
        {
            var booking = await IdAsync(BookAsync(owner, dining, Day(day, hour), Day(day, hour + 0.75), people));
            await app.ChangeAsync(db => db.ClubReservations.Single(b => b.Id == booking).Status = status);
        }
        await AnswerAsync(await BookAsync(owner, court, Day(1, 9), Day(1, 10), 2, anna));
        var gala = await IdAsync(owner.PostAsync("/api/events", Body(new { name = "Gala", startAtUtc = Day(2, 19), endAtUtc = Day(2, 23), capacity = 1, status = "Published" })));
        foreach (var name in new[] { "Beat", "Carla" }) await AnswerAsync(await owner.PostAsync($"/api/events/{gala}/attendees", Body(new { memberId = await MemberAsync(owner, name) })));
        await IdAsync(owner.PostAsync("/api/events", Body(new { name = "Not yet public", startAtUtc = Day(2, 19), endAtUtc = Day(2, 23), status = "Draft" })));
        await IdAsync(owner.PostAsync("/api/private-events", Body(new
        {
            title = "Wedding", contactId = await IdAsync(owner.PostAsync("/api/contacts", Body(new { name = "Nora Moser", email = "nora@example.com" }))), startAtUtc = Day(4, 18), endAtUtc = Day(4, 23), guestCount = 40, resourceIds = new[] { salon, court },
        })));
        async Task<JsonElement> BookingsAsync(object asked) => await LookAsync(owner, asked);

        var answer = await BookingsAsync(new { what = "bookings", from = Named(1), to = Named(31) });

        answer.GetProperty("days").EnumerateArray().Select(d => $"{d.GetProperty("day")}: {d.GetProperty("morning")}, {d.GetProperty("lunch")}, {d.GetProperty("dinner")}, {d.GetProperty("notConfirmed")} not confirmed"
                + string.Concat(d.GetProperty("elsewhere").EnumerateArray().Select(e => $"; {e.GetProperty("key")} {e.GetProperty("count")}"))
                + string.Concat(d.GetProperty("events").EnumerateArray().Select(e => $"; {e.GetProperty("name")} {e.GetProperty("people")}, {e.GetProperty("waiting")} waiting, {e.GetProperty("state")}")))
            .Should().Equal($"{Named(1)}: 2, 6, 4, 1 not confirmed; Court 2", $"{Named(2)}: 0, 0, 3, 3 not confirmed; Gala 1, 1 waiting, Published", $"{Named(4)}: 0, 0, 0, 0 not confirmed; Wedding 40, 0 waiting, Enquiry");
        Items(answer).Where(b => b.GetProperty("name").GetString()!.Contains("Wedding")).Select(b => b.GetProperty("people").GetInt32()).Should().Equal([40, 40], "as many as are expected, not as many as each space holds");
        // Which state somebody asks for is a question about the list: the table is for the kitchen, and says so.
        var unconfirmed = await BookingsAsync(new { what = "bookings", from = Named(1), to = Named(31), state = "Pending" });
        unconfirmed.GetProperty("total").GetInt32().Should().Be(4, "two tables, and the two spaces that are held for the wedding");
        (unconfirmed.GetProperty("days").GetRawText(), unconfirmed.GetProperty("daysHaveAll").GetBoolean()).Should().Be((answer.GetProperty("days").GetRawText(), true));
        // One that began the evening before and ends after midnight is of that evening.
        await IdAsync(BookAsync(owner, dining, Day(9, 23), Day(10, 1), 6));
        (await BookingsAsync(new { what = "bookings", from = Named(10), to = Named(10) })).GetProperty("days").GetArrayLength().Should().Be(0);
        (await BookingsAsync(new { what = "bookings", from = Named(9), to = Named(10) })).GetProperty("days").EnumerateArray().Select(d => $"{d.GetProperty("day")}: {d.GetProperty("dinner")}").Should().Equal($"{Named(9)}: 6");
        foreach (var asked in new object[] { new { what = "bookings" }, new { what = "bookings", from = Named(1), to = Named(32) }, new { what = "bookings", from = Named(1), to = Named(3), member = anna } })
            (await BookingsAsync(asked)).GetProperty("days").ValueKind.Should().Be(JsonValueKind.Null, JsonSerializer.Serialize(asked));
        (await BookingsAsync(new { what = "bookings", from = Named(2), to = Named(2), space = "court" })).GetProperty("days").GetArrayLength().Should().Be(0, "the gala is not on the court");
    }

    /// <summary>In Zurich the clocks change between the 25th and the 31st of March and of October.</summary>
    [Fact]
    public async Task ADayOnWhichTheClocksChangeCountsAsOneDay()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        await SpaceAsync(owner, "Salon", 80);
        object Asked(string what, string from, string to) => new { what, from = $"{Now.Year + 1}-{from}", to = $"{Now.Year + 1}-{to}" };
        async Task<JsonValueKind> DaysAsync(string from, string to) => (await LookAsync(owner, Asked("bookings", from, to))).GetProperty("days").ValueKind;

        (await DaysAsync("03-20", "04-19"), await DaysAsync("03-20", "04-20")).Should().Be((JsonValueKind.Array, JsonValueKind.Null), "31 days are added up by day, and 32 are not");
        (await DaysAsync("10-20", "11-19"), await DaysAsync("10-20", "11-20")).Should().Be((JsonValueKind.Array, JsonValueKind.Null));
        Items(await LookAsync(owner, Asked("free", "10-20", "11-02"))).Should().ContainSingle("these are 14 days, of which one has 25 hours");
        await (await owner.PostAsync("/api/assistant/look/club", Body(Asked("free", "03-20", "04-03")))).ShouldSayAsync(HttpStatusCode.BadRequest, "14 days");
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

        // The app saves the day that was typed as its midnight in UTC, which is over all day long.
        await app.ChangeAsync(db => db.ClubMembers.Single(m => m.FirstName == "Beat").RenewsAtUtc = WorkspaceToday);
        var last = Items(await LookAsync(owner, new { what = "renewals" }))[0];
        $"{last.GetProperty("name")}, {last.GetProperty("ends")}, {last.GetProperty("daysLeft")}, {last.GetProperty("stage")}".Should().Be($"Beat Keller, {Named(0)}, 0, Upcoming");
    }

    // ── members ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhoIsAtRiskIsSaidToEverybodyInTheWorkspace_AndNeverWhy()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        foreach (var (name, level, score) in new[] { ("Anna", "at_risk", 71), ("Beat", "watch", 45), ("Carla", "low", 10), ("Dora", "at_risk", 90) })
        {
            var id = await MemberAsync(owner, name);
            await app.ChangeAsync(db => db.ClubMemberRisks.Add(new ClubMemberRisk
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = id, Score = score, Level = level, ComputedAtUtc = Now,
                FactorsJson = """[{"key":"overdue","label":"Owes for three months","points":40}]""",
            }));
        }

        await app.ChangeAsync(db => db.ClubVisits.AddRange(db.ClubMembers.Where(m => m.FirstName == "Dora").ToList().SelectMany(m => new[] { 40, 12, 70 }.Select(days => new ClubVisit
        {
            Id = Guid.NewGuid(), OrganizationId = club, MemberId = m.Id, MemberName = "Dora Keller", Venue = "Bar", VisitedAtUtc = Day(-days, 18),
        }))));
        await app.ChangeAsync(db =>
        {
            var concert = new ClubEvent { Id = Guid.NewGuid(), OrganizationId = club, Name = "Concert", Status = ClubEventStatuses.Completed, StartAtUtc = Day(-9, 19), EndAtUtc = Day(-9, 22), CreatedAtUtc = Now, UpdatedAtUtc = Now };
            db.ClubEvents.Add(concert);
            db.ClubEventRegistrations.Add(new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = club, EventId = concert.Id, MemberId = db.ClubMembers.Single(m => m.FirstName == "Anna").Id, Name = "Anna", Status = RegistrationStatuses.CheckedIn, RegisteredAtUtc = Now });
        });

        var answer = await LookAsync(owner, new { what = "at_risk" });

        Names(answer).Should().Equal("Dora Keller", "Anna Keller");
        answer.GetRawText().Should().NotContain("Owes").And.NotContain("overdue");
        Items(answer)[0].EnumerateObject().Select(p => p.Name).Should().Equal("memberId", "name", "level", "tier", "lastVisit", "cameSince", "renews");
        Items(answer)[0].GetProperty("lastVisit").GetDateTime().Should().Be(Day(-12, 18));
        Items(answer)[1].GetProperty("lastVisit").ValueKind.Should().Be(JsonValueKind.Null, "she never came");
        Items(answer).Select(m => m.GetProperty("cameSince").GetString()).Should().Equal([null, $"once: Concert (event), {Named(-9)}"], "but to an event");
        Names(await LookAsync(owner, new { what = "at_risk", take = 1, page = 2 })).Should().Equal("Anna Keller");
        Names(await LookAsync(owner, new { what = "at_risk", state = "watch" })).Should().Equal("Beat Keller");
        foreach (var preset in MemberPermissions.Presets.Where(p => p.Key != "owner"))
        {
            // The app's own list of them takes no permission either.
            var colleague = await ColleagueAsync(app, owner, club, preset.Key);
            using var inTheApp = JsonDocument.Parse(await colleague.GetStringAsync("/api/retention/members?level=at_risk"));
            inTheApp.RootElement.GetArrayLength().Should().Be(2);
            Names(await LookAsync(colleague, new { what = "at_risk" })).Should().Equal(["Dora Keller", "Anna Keller"], preset.Key);
        }
    }

    [Fact]
    public async Task WhoHasNotBeenHereIsAnActiveMemberWithoutAVisitSince_WhoseMembershipEndsSoonestFirst()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        async Task<JsonElement> MemberPageAsync(string first)
        {
            var id = Guid.Empty;
            await app.ChangeAsync(db => id = db.ClubMembers.Single(m => m.FirstName == first).Id);
            return (await AnswerAsync(await owner.GetAsync($"/api/assistant/look/record/member/{id}"))).GetProperty("facts");
        }
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            ClubEvent Event(string name, int day) => new() { Id = Guid.NewGuid(), OrganizationId = club, Name = name, Status = ClubEventStatuses.Completed, StartAtUtc = Day(day, 19), EndAtUtc = Day(day, 22), CreatedAtUtc = Now, UpdatedAtUtc = Now };
            var (concert, regatta) = (Event("Concert", -9), Event("Regatta", -60));
            db.ClubEvents.AddRange(concert, regatta);
            void Member(string first, int renews, int[] visits, string status = "Active", int joined = -400, int? starts = null, bool erased = false, string? atConcert = null, bool atRegatta = false, (int Day, string Space, string Status)[]? bookings = null)
            {
                var member = new ClubMember
                {
                    Id = Guid.NewGuid(), OrganizationId = club, OwnerUserId = ownerId, FirstName = first, LastName = "Keller", Email = $"{first}@example.com", Tier = "Gold", Status = status,
                    JoinedAtUtc = Day(joined, 12), StartsOnUtc = starts is int day ? Day(day, 12) : null, RenewsAtUtc = Day(renews, 12), ErasedAtUtc = erased ? Now : null,
                };
                db.ClubMembers.Add(member);
                db.ClubVisits.AddRange(visits.Select(v => new ClubVisit { Id = Guid.NewGuid(), OrganizationId = club, MemberId = member.Id, MemberName = first, Venue = "Bar", VisitedAtUtc = Day(v, 18), Notes = "In a bad mood" }));
                void At(ClubEvent ev, string how) => db.ClubEventRegistrations.Add(new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = club, EventId = ev.Id, MemberId = member.Id, Name = first, Status = how, RegisteredAtUtc = Now });
                if (atConcert != null) At(concert, atConcert);
                if (atRegatta) At(regatta, RegistrationStatuses.CheckedIn);
                db.ClubReservations.AddRange((bookings ?? []).Select(b => Booked(club, member.Id, b.Space, Day(b.Day, 20), b.Status)));
            }
            Member("Anna", 90, [-50, -70], atConcert: RegistrationStatuses.CheckedIn, atRegatta: true, bookings: [(-12, "Sauna", ReservationStatuses.Completed)]);
            Member("Beat", 20, [-50, -3]);
            Member("Carla", 10, [], atConcert: RegistrationStatuses.NoShow, bookings: [(-6, "Bar", ReservationStatuses.NoShow), (-5, "Bar", ReservationStatuses.Cancelled), (-4, "Bar", ReservationStatuses.Confirmed), (2, "Bar", ReservationStatuses.Completed)]);
            Member("Dora", 30, [-20], atRegatta: true, bookings: [(-20, "Bar", ReservationStatuses.Completed)]);
            Member("Ines", 60, [-45], bookings: [(-30, "Padel court", ReservationStatuses.Completed), (-1, "Dining room", ReservationStatuses.CheckedIn)]);
            Member("Emil", 5, [-100], status: "Paused");
            Member("Fritz", 5, [], joined: -8);
            Member("Gina", 5, [], starts: -8);
            Member("Hugo", 5, [], erased: true);
        });
        static List<string> Said(JsonElement answer) => Items(answer).Select(m =>
            $"{m.GetProperty("name")}, {(m.GetProperty("lastVisit").ValueKind == JsonValueKind.Null ? "never" : RegionalSettings.TodayIn(Zurich, m.GetProperty("lastVisit").GetDateTime()).ToString("yyyy-MM-dd"))}, {m.GetProperty("cameSince")}, renews {m.GetProperty("renews")}").ToList();

        var answer = await LookAsync(owner, new { what = "not_seen" });

        string carla = $"Carla Keller, never, , renews {Named(10)}, in 10 days", ines = $"Ines Keller, {Named(-45)}, 2 times, last: Dining room (booking), {Named(-1)}, renews {Named(60)}", anna = $"Anna Keller, {Named(-50)}, 2 times, last: Concert (event), {Named(-9)}, renews {Named(90)}";
        Said(answer).Should().Equal([carla, ines, anna], "nobody came to a booking that was cancelled, missed or never marked");
        Groups(answer).Should().Be("No event and no booking either 1, Came to an event or a booking 2");
        answer.GetProperty("from").GetDateTime().Should().Be(RegionalSettings.StartOfDayUtc(RegionalSettings.TodayIn(Zurich, Now).AddMonths(-1), Zurich), "left out, it is a month");
        answer.GetRawText().Should().NotContainAny("bad mood", "example.com");
        var later = await LookAsync(owner, new { what = "not_seen", since = Named(-19) });
        Said(later).Should().Equal([carla, $"Dora Keller, {Named(-20)}, , renews {Named(30)}, in 30 days", ines, anna], "an event before the last visit, or a booking of the same day, says nothing new");
        Groups(later).Should().Be("No event and no booking either 2, Came to an event or a booking 2");
        var lately = await LookAsync(owner, new { what = "not_seen", since = Named(-2) });
        Names(lately).Should().Equal(["Fritz Keller", "Gina Keller", "Carla Keller", "Beat Keller", "Dora Keller", "Ines Keller", "Anna Keller"], "they were members by then");
        Groups(lately).Should().Be("No event and no booking either 6, Came to an event or a booking 1", "the concert was before that day");
        var second = await LookAsync(owner, new { what = "not_seen", since = Named(-19), take = 1, page = 2 });
        (second.GetProperty("total").GetInt32(), Names(second).Single()).Should().Be((4, "Dora Keller"));
        second.GetProperty("groups")[0].GetProperty("count").GetInt32().Should().Be(2, "it counts all of them, not the page");

        // What was decided on the renewals board counts more than the day: Carla does not go on, and Ines went on after a "no" of last year.
        await app.ChangeAsync(db =>
        {
            ClubRenewal NotRenewing(string first, int day) => new() { Id = Guid.NewGuid(), OrganizationId = club, MemberId = db.ClubMembers.Single(m => m.FirstName == first).Id, EndsAtUtc = Day(day, 12), Stage = RenewalStages.Lapsed, CreatedAtUtc = Now };
            db.ClubRenewals.AddRange(NotRenewing("Carla", 10), NotRenewing("Ines", -305));
        });
        Items(await LookAsync(owner, new { what = "not_seen" })).Select(m => m.GetProperty("renews").GetString()).Should().Equal($"no, it ends on {Named(10)}, in 10 days", Named(60), Named(90));
        (await MemberPageAsync("Carla")).GetProperty("renews").GetString().Should().Be($"no, it ends on {Named(10)}, in 10 days");
        (await MemberPageAsync("Ines")).GetProperty("renews").GetString().Should().Be(Named(60));
        await app.ChangeAsync(db => db.ClubMembers.Single(m => m.FirstName == "Ines").Status = "Cancelled");
        (await MemberPageAsync("Ines")).TryGetProperty("renews", out _).Should().BeFalse("what is over is not renewed");
    }

    [Fact]
    public async Task AnniversariesAreOfTheTimeAsked_AlsoOverNewYear_AndAFortnightWhenNobodySays()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var today = RegionalSettings.TodayIn(Zurich, Now);
        // Only whole leap years before a 29 February has somebody joined on that day.
        int Years(int on, int years) => today.AddDays(on) is { Month: 2, Day: 29 } ? (years + 3) / 4 * 4 : years;
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            foreach (var (first, on, years, status) in new[] { ("Anna", 0, 2, "Active"), ("Beat", 13, 1, "Active"), ("Carla", 14, 3, "Active"), ("Dora", 40, 5, "Active"), ("Emil", 3, 2, "Paused"), ("Fritz", 3, 0, "Active") })
                db.ClubMembers.Add(new ClubMember
                {
                    Id = Guid.NewGuid(), OrganizationId = club, OwnerUserId = ownerId, FirstName = first, LastName = "Keller", Email = $"{first}@example.com", Tier = "Gold", Status = status,
                    // Shortly after midnight in Zurich: the day before in UTC.
                    JoinedAtUtc = RegionalSettings.StartOfDayUtc(today.AddDays(on).AddYears(-Years(on, years)), Zurich).AddMinutes(20), RenewsAtUtc = Day(90),
                });
        });
        async Task<List<string>> Said(object asked) => Items(await LookAsync(owner, asked)).Select(a => $"{a.GetProperty("name")}, {a.GetProperty("on")}: {a.GetProperty("years")}").ToList();

        var (anna, beat, carla, dora) = (Years(0, 2), $"Beat Keller, {Named(13)}: {Years(13, 1)}", $"Carla Keller, {Named(14)}: {Years(14, 3)}", $"Dora Keller, {Named(40)}: {Years(40, 5)}");
        (await Said(new { what = "anniversaries" })).Should().Equal($"Anna Keller, {Named(0)}: {anna}", beat);
        var answer = await LookAsync(owner, new { what = "anniversaries" });
        (answer.GetProperty("from").GetDateTime(), answer.GetProperty("to").GetDateTime()).Should().Be((Day(0), Day(14)), "how far the list goes has to be said");
        (await Said(new { what = "anniversaries", from = Named(14), to = Named(60) })).Should().Equal(carla, dora);
        (await Said(new { what = "anniversaries", from = Named(13), to = Named(13) })).Should().Equal(new[] { beat }, "Carla has hers the day after");
        // Anna had hers today, so her next one counts a year more. Emil is paused, and Fritz has not been here a year by then.
        var nextYear = $"{today.AddYears(1):yyyy-MM-dd}";
        (await Said(new { what = "anniversaries", from = Named(1), to = nextYear })).Should().Equal(beat, carla, dora, $"Anna Keller, {nextYear}: {anna + 1}");
    }

    [Fact]
    public async Task ApplicationsSayWhereTheyStand_AndWhoProposedThem_ButNotWhatWasNoted()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var anna = await MemberAsync(owner, "Anna");
        Task<Guid> ApplyAsync(string first, Guid? proposer = null) => IdAsync(owner.PostAsync("/api/applications", Body(new
        {
            firstName = first, lastName = "Moser", email = $"{first}@example.com", phone = "+41 44 000 00 00", requestedTier = "Gold", reasonForJoining = "Lonely", proposerMemberId = proposer,
        })));
        await ApplyAsync("Paul", anna);
        var waiting = await ApplyAsync("Rita");
        await AnswerAsync(await owner.PostAsync($"/api/applications/{waiting}/status", Body(new { status = "Waitlisted", reviewerNotes = "Knows nobody" })));
        await app.ChangeAsync(db => db.ClubApplications.Add(new ClubApplication
        {
            Id = Guid.NewGuid(), OrganizationId = club, FirstName = "Ugo", LastName = "Blanc", Email = "ugo@example.com", RequestedTier = "Silver", Source = ApplicationSources.PublicForm,
            ReferredByName = "A friend", SubmittedAtUtc = Now.AddDays(-40),
        }));

        var answer = await LookAsync(owner, new { what = "applications" });

        Items(answer).Select(a => $"{a.GetProperty("name")}, {a.GetProperty("tier")}: {a.GetProperty("state")}, {a.GetProperty("proposer")}, {a.GetProperty("referredBy")}, {a.GetProperty("fromOutside")}")
            .Should().BeEquivalentTo("Paul Moser, Gold: Submitted, Anna Keller, , False", "Rita Moser, Gold: Waitlisted, , , False", "Ugo Blanc, Silver: Submitted, , A friend, True");
        Groups(answer).Should().Be("Submitted 2, Waitlisted 1");
        answer.GetRawText().Should().NotContainAny("Knows nobody", "Lonely", "+41", "example.com");
        Names(await LookAsync(owner, new { what = "applications", state = "waitlisted" })).Should().Equal("Rita Moser");
        Names(await LookAsync(owner, new { what = "applications", to = Named(-30) })).Should().Equal("Ugo Blanc");
        (await LookAsync(owner, new { what = "applications", state = "Under review" })).GetProperty("total").GetInt32().Should().Be(0);
        async Task<JsonValueKind> DecidedAsync(string state) => Items(await LookAsync(owner, new { what = "applications", state }))[0].GetProperty("decided").ValueKind;
        (await DecidedAsync("waitlisted")).Should().Be(JsonValueKind.String);
        await AnswerAsync(await owner.PostAsync($"/api/applications/{waiting}/status", Body(new { status = "UnderReview" })));
        (await DecidedAsync("Under review")).Should().Be(JsonValueKind.Null, "it was opened again, and waits");
    }

    [Fact]
    public async Task ApplicationsToDecideAreThoseNobodyHasDecidedOn_TheOneThatWaitsLongestFirst()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        await app.ChangeAsync(db =>
        {
            foreach (var (name, days, status) in new[] { ("Anna", 3, "Submitted"), ("Beat", 20, "UnderReview"), ("Carla", 40, "Approved"), ("Dora", 1, "Rejected"), ("Emil", 9, "Submitted"), ("Fritz", 60, "Waitlisted") })
                db.ClubApplications.Add(new ClubApplication
                {
                    // Late in the evening: it counts as a day from midnight on.
                    Id = Guid.NewGuid(), OrganizationId = club, FirstName = name, LastName = "Moser", Email = $"{name}@example.com", RequestedTier = "Gold", Status = status, SubmittedAtUtc = Day(-days, 23.5),
                });
        });
        static List<string> Said(JsonElement answer) => Items(answer).Select(a => $"{a.GetProperty("name")} {a.GetProperty("waitingDays")}").ToList();

        var toDecide = await LookAsync(owner, new { what = "applications", state = "to decide" });
        Said(toDecide).Should().Equal("Beat Moser 20", "Emil Moser 9", "Anna Moser 3");
        (toDecide.GetProperty("total").GetInt32(), toDecide.GetProperty("toDecide").GetInt32(), Groups(toDecide)).Should().Be((3, 3, "Submitted 2, Under review 1"));

        var all = await LookAsync(owner, new { what = "applications" });
        Said(all).Should().Equal("Beat Moser 20", "Emil Moser 9", "Anna Moser 3", "Dora Moser ", "Carla Moser ", "Fritz Moser ");
        var submitted = await LookAsync(owner, new { what = "applications", state = "Submitted" });
        (submitted.GetProperty("total").GetInt32(), submitted.GetProperty("toDecide").GetInt32()).Should().Be((2, 3), "one more waits in another state");
        (await LookAsync(owner, new { what = "applications", from = Named(-10) })).GetProperty("toDecide").GetInt32().Should().Be(2, "of the time asked");

        foreach (var preset in MemberPermissions.Presets.Where(p => p.Key != "owner"))
        {
            var colleague = await ColleagueAsync(app, owner, club, preset.Key);
            (await LookAsync(colleague, new { what = "applications" })).GetProperty("mayDecide").GetBoolean().Should().Be(preset.Permissions.Contains(MemberPermissions.ClubMembers), preset.Key);
        }
    }

    [Fact]
    public async Task VisitsAreTodaysUnlessAnotherTimeIsAsked_AndAMembersLastOneIsFoundHoweverLongAgo()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var (anna, beat) = (await MemberAsync(owner, "Anna"), await MemberAsync(owner, "Beat"));
        await app.ChangeAsync(db =>
        {
            void Visit(Guid member, string name, DateTime at, int guests, string venue = "Lounge") => db.ClubVisits.Add(new ClubVisit
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = member, MemberName = name, MemberTier = "Gold", Venue = venue, VisitedAtUtc = at, GuestCount = guests, Notes = "In a bad mood",
            });
            // All at the same moment, told apart by their guests.
            for (var guests = 0; guests < 5; guests++) Visit(beat, "Beat Keller", Day(0, 1), guests);
            Visit(anna, "Anna Keller", Day(-1, 23.5), 0, "Bar");
            Visit(anna, "Anna Keller", Day(-400, 12), 0);
            db.ClubReservations.AddRange(Booked(club, anna, "Sauna", Day(0)), Booked(club, beat, "Sauna", Day(-1, 10)));
        });

        var today = await LookAsync(owner, new { what = "visits", take = 3 });
        today.GetProperty("total").GetInt32().Should().Be(5);
        Items(today).Concat(Items(await LookAsync(owner, new { what = "visits", take = 3, page = 2 }))).Select(v => v.GetProperty("guests").GetInt32())
            .Should().BeEquivalentTo([0, 1, 2, 3, 4], "no page skips or repeats one");
        Names(await LookAsync(owner, new { what = "visits", from = Named(-1), to = Named(-1) })).Should().Equal("Anna Keller");
        Groups(await LookAsync(owner, new { what = "visits", from = Named(-7) })).Should().Be("Lounge 5, Bar 1");
        var annas = await LookAsync(owner, new { what = "visits", member = anna, take = 1 });
        (annas.GetProperty("total").GetInt32(), Items(annas)[0].GetProperty("when").GetDateTime()).Should().Be((2, Day(-1, 23.5)));
        annas.GetProperty("cameSince").GetString().Should().Be($"once: Sauna (booking), {Named(0)}", "her last visit is not when she was last here");
        (await LookAsync(owner, new { what = "visits", member = beat })).GetProperty("cameSince").GetString().Should().Be("no event and no booking", "without a word nobody knows whether it was looked at");
        today.TryGetProperty("cameSince", out _).Should().BeFalse();
        annas.GetRawText().Should().NotContain("bad mood");
    }

    [Fact]
    public async Task CirclesSayHowManyShareThem_AndOneSaysWho()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        await (await owner.PostAsync("/api/assistant/look/club", Body(new { what = "circles" }))).ShouldSayAsync(HttpStatusCode.BadRequest, "no circles");
        await AnswerAsync(await owner.PostAsync("/api/custom-fields/presets/interests", null));
        foreach (var (name, interests) in new[] { ("Anna", new[] { "Wine", "Golf" }), ("Beat", new[] { "Wine" }), ("Carla", Array.Empty<string>()) })
            (await owner.PutAsync("/api/custom-fields/values", Body(new { entityType = "member", recordId = await MemberAsync(owner, name), values = new { interests } }))).EnsureSuccessStatusCode();

        Items(await LookAsync(owner, new { what = "circles" })).Take(2).Select(c => $"{c.GetProperty("name")} {c.GetProperty("members")}").Should().Equal("Wine 2", "Golf 1");
        await app.ChangeAsync(db => db.ClubReservations.Add(Booked(club, db.ClubMembers.Single(m => m.FirstName == "Beat").Id, "Sauna", Day(-3, 10))));
        Items(await LookAsync(owner, new { what = "circles", circle = "wine" })).Select(m => $"{m.GetProperty("name")}, {m.GetProperty("cameSince")}")
            .Should().Equal("Anna Keller, ", $"Beat Keller, once: Sauna (booking), {Named(-3)}");
        await (await owner.PostAsync("/api/assistant/look/club", Body(new { what = "circles", circle = "Chess boxing" }))).ShouldSayAsync(HttpStatusCode.BadRequest, "Golf");
    }

    // ── companies and private events ─────────────────────────────────────────

    [Fact]
    public async Task ACompanysMembershipSaysWhoHoldsASeatNow_AndWhetherItRenews()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);
        var company = await IdAsync(owner.PostAsync("/api/companies", Body(new { name = "Acme" })));
        Task<Guid> MembershipAsync(string name) => IdAsync(owner.PostAsync("/api/corporate-memberships", Body(new
        {
            companyId = company, name, seats = 3, startsAtUtc = Day(-30), termMonths = 12, billingEmail = "accounts@example.com", notes = "Pays late",
        })));
        var (seats, over) = (await MembershipAsync("Seats"), await MembershipAsync("Over"));
        foreach (var name in new[] { "Anna", "Beat" })
            await AnswerAsync(await owner.PostAsync($"/api/corporate-memberships/{seats}/nominees", Body(new { memberId = await MemberAsync(owner, name) })));
        await app.ChangeAsync(db =>
        {
            db.ClubCorporateNominees.Single(n => n.MemberName == "Beat Keller").RemovedAtUtc = Now;
            var ended = db.ClubCorporateMemberships.Single(m => m.Id == over);
            (ended.Status, ended.EndedAtUtc, ended.EndedReason, ended.RenewsAtUtc) = ("Ended", Now, "Quarrel", Day(400));
        });

        var answer = await LookAsync(owner, new { what = "company_memberships" });

        Groups(answer).Should().Be("Active 1, Ended 1");
        Names(answer).Should().Equal(new[] { "Over", "Seats" }, "the one ended today, whatever day it would have renewed");
        var (ended, held) = (Items(answer)[0], Items(answer)[1]);
        (held.GetProperty("company").GetString(), held.GetProperty("seats").GetInt32(), held.GetProperty("seatsTaken").GetInt32(), held.GetProperty("renews").GetBoolean()).Should().Be(("Acme", 3, 1, true));
        held.GetProperty("members").EnumerateArray().Select(m => m.GetProperty("name").GetString()).Should().Equal("Anna Keller");
        held.GetProperty("since").GetString().Should().Be(Named(-30));
        (held.GetProperty("feeEntered").GetBoolean(), held.GetProperty("whyWritten").GetBoolean(), held.GetProperty("remarkWritten").GetBoolean()).Should().Be((false, false, true));
        (ended.GetProperty("ends").GetString(), ended.GetProperty("renews").GetBoolean()).Should().Be((Named(0), false));
        answer.GetRawText().Should().NotContainAny("Quarrel", "Pays late", "accounts@");
        Names(await LookAsync(owner, new { what = "company_memberships", state = "ended" })).Should().Equal("Over");
        Names(await LookAsync(owner, new { what = "company_memberships", from = Named(0), to = Named(1) })).Should().Equal("Over");
        Names(await LookAsync(owner, new { what = "company_memberships", from = Named(1), to = Named(500) })).Should().Equal("Seats");

        // The company's own page says the same, of the one that runs, and never "renews" of one that does not.
        (await OnThePageAsync()).Should().MatchRegex("^Seats, Active, 1 of 3 seats taken, renews: 20[0-9-]{8}, notes are entered, which no page of the app shows, no fee is entered$");
        await app.ChangeAsync(db =>
        {
            var ending = db.ClubCorporateMemberships.Single(m => m.Id == seats);
            (ending.NotRenewing, ending.NotRenewingReason, ending.DuesSubscriptionId) = (true, "They move to Basel", Guid.NewGuid());
        });
        (await OnThePageAsync()).Should().MatchRegex("^Seats, Active, 1 of 3 seats taken, renews: no, it ends on 20[0-9-]{8}, why stands on the company's page, notes are entered, which no page of the app shows, the fee stands on the company's page$");
        var ends = await LookAsync(owner, new { what = "company_memberships", state = "active" });
        (Items(ends)[0].GetProperty("feeEntered").GetBoolean(), Items(ends)[0].GetProperty("whyWritten").GetBoolean()).Should().Be((true, true));
        ends.GetRawText().Should().NotContain("Basel");
        await app.ChangeAsync(db => db.ClubCorporateMemberships.Remove(db.ClubCorporateMemberships.Single(m => m.Id == seats)));
        (await OnThePageAsync()).Should().Be($"Over, Ended on {Named(0)}, notes are entered, which no page of the app shows");

        async Task<string?> OnThePageAsync() => (await AnswerAsync(await owner.GetAsync($"/api/assistant/look/record/company/{company}"))).GetProperty("facts").GetProperty("clubMembership").GetString();
    }

    [Fact]
    public async Task APrivateEventSaysWhoseItIs_WhereAndHowMany_ButNoPriceAndNoNote()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var company = await IdAsync(owner.PostAsync("/api/companies", Body(new { name = "Acme" })));
        var contact = await IdAsync(owner.PostAsync("/api/contacts", Body(new { name = "Nora Moser", email = "nora@example.com" })));
        var (salon, terrace) = (await SpaceAsync(owner, "Salon", 80), await SpaceAsync(owner, "Terrace", 90));
        Task<Guid> PlanAsync(string title, int day, Guid? companyId, Guid? contactId, params Guid[] resourceIds) => IdAsync(owner.PostAsync("/api/private-events", Body(new
        {
            title, companyId, contactId, startAtUtc = Day(day, 18), endAtUtc = Day(day, 23), guestCount = 40, resourceIds, notes = "Keep the brothers apart",
            lines = new[] { new { name = "Dinner", quantity = 40, unitPrice = 123.45 } },
        })));
        var party = await PlanAsync("Summer party", 5, company, null, salon, terrace);
        await PlanAsync("Wedding", 9, null, contact, salon);
        foreach (var guest in new[] { "Tom", "Nina" }) await AnswerAsync(await owner.PostAsync($"/api/private-events/{party}/guests", Body(new { name = guest, email = "tom@example.com" })));
        await app.ChangeAsync(db => db.ClubPrivateEventGuests.Single(g => g.Name == "Nina").CheckedInAtUtc = Now);

        var answer = await LookAsync(owner, new { what = "private_events" });

        Items(answer).Select(e => $"{e.GetProperty("title")} for {e.GetProperty("for")}: {e.GetProperty("people")} people, {e.GetProperty("named")} named, {e.GetProperty("arrived")} let in, {string.Join(" and ", e.GetProperty("spaces").EnumerateArray())}")
            .Should().Equal("Summer party for Acme: 40 people, 2 named, 1 let in, Salon and Terrace", "Wedding for Nora Moser: 40 people, 0 named, 0 let in, Salon");
        Groups(answer).Should().Be("Enquiry 2");
        Items(answer).Select(e => $"holds {e.GetProperty("holds")}, the largest {e.GetProperty("holdsInOne")}, menu {e.GetProperty("menuEntered")}, deposit {e.GetProperty("depositAsked")}, remark {e.GetProperty("remarkWritten")}")
            .Should().Equal("holds 170, the largest 90, menu True, deposit False, remark True", "holds 80, the largest 80, menu True, deposit False, remark True");
        answer.GetRawText().Should().NotContainAny("123.45", "4938.0", "brothers", "example.com");
        await app.ChangeAsync(db =>
        {
            db.ClubReservations.Single(b => b.PrivateEventId == party && b.ResourceId == terrace).Status = "Cancelled";
            db.ClubPrivateEvents.Single(e => e.Id == party).DepositChargeId = Guid.NewGuid();
        });
        var left = Items(await LookAsync(owner, new { what = "private_events" }))[0];
        $"{string.Join(" and ", left.GetProperty("spaces").EnumerateArray())}, holds {left.GetProperty("holds")}, deposit {left.GetProperty("depositAsked")}".Should().Be("Salon, holds 80, deposit True");
        Names(await LookAsync(owner, new { what = "private_events", from = Named(8) }), "title").Should().Equal("Wedding");
        (await LookAsync(owner, new { what = "private_events", state = "Confirmed" })).GetProperty("total").GetInt32().Should().Be(0);
        foreach (var (preset, may) in new[] { ("membership_director", true), ("front_desk", false), ("read_only", false) })
            (await LookAsync(await ColleagueAsync(app, owner, club, preset), new { what = "private_events" })).GetProperty("mayChange").GetBoolean().Should().Be(may, preset);

        await AnswerAsync(await owner.PutAsync($"/api/private-events/{party}", Body(new { resourceIds = new[] { terrace } })));
        Items(await LookAsync(owner, new { what = "private_events" }))[0].GetProperty("spaces").EnumerateArray().Select(s => s.GetString()).Should().Equal(new[] { "Terrace" }, "it was moved out of the salon");
    }

    // ── counts ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheClubIsCountedByMonth_AndWhoeverLeftUnnoticedIsSaidApart()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var firstOfMonth = RegionalSettings.TodayIn(Zurich, Now).AddDays(1 - RegionalSettings.TodayIn(Zurich, Now).Day);
        DateTime Month(int monthsOn) => RegionalSettings.StartOfDayUtc(firstOfMonth.AddMonths(monthsOn), Zurich);
        string Name(int monthsOn) => firstOfMonth.AddMonths(monthsOn).ToString("yyyy-MM");
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            Guid Member(string tier, string status, DateTime joined, DateTime? lapsed = null)
            {
                var member = new ClubMember
                {
                    Id = Guid.NewGuid(), OrganizationId = club, OwnerUserId = ownerId, FirstName = "Nora", LastName = "Keller", Email = "nora@example.com", Tier = tier, Status = status,
                    JoinedAtUtc = joined, RenewsAtUtc = Now.AddDays(90), BillingLapsedAtUtc = lapsed,
                };
                db.ClubMembers.Add(member);
                return member.Id;
            }
            Member("Gold", "Active", Month(-2));
            Member("Gold", "Active", Month(-1).AddMinutes(-1));
            Member("Silver", "Active", Month(-1));
            Member("Silver", "Active", Month(-30));
            Member("Gold", "Pending", Month(0));
            Member("Gold", "Lapsed", Month(-30), lapsed: Month(-1).AddDays(3));
            Member("Gold", "Cancelled", Month(-30));
            var cancelled = Member("Gold", "Cancelled", Month(-30));
            foreach (var (at, summary) in new[] { (Month(-2).AddDays(1), "Updated status"), (Month(0).AddMinutes(1), "Updated phone") })
                db.AuditEvents.Add(new AuditEvent
                {
                    Id = Guid.NewGuid(), OrganizationId = club, OwnerUserId = ownerId, EntityType = "member", EntityId = cancelled, Action = "updated", Summary = summary, ActorName = "Olga", CreatedAtUtc = at,
                });
        });

        var answer = await LookAsync(owner, new { what = "counts", from = Month(-2).ToString("O") });

        string Said(string list) => string.Join(", ", answer.GetProperty(list).EnumerateArray().Select(g => $"{g.GetProperty("key")} {g.GetProperty("count")}"));
        Said("members").Should().Be("Active 4, Cancelled 2, Lapsed 1, Pending 1");
        Said("activeByTier").Should().Be("Gold 2, Silver 2");
        answer.GetProperty("months").EnumerateArray().Select(m => $"{m.GetProperty("month").GetString()}: {m.GetProperty("joined")} joined, {m.GetProperty("left")} left")
            .Should().Equal($"{Name(-2)}: 2 joined, 1 left", $"{Name(-1)}: 1 joined, 1 left", $"{Name(0)}: 1 joined, 0 left");
        answer.GetProperty("leftUnknownWhen").GetInt32().Should().Be(1);
        string On(JsonElement counts, string when) => $"{counts.GetProperty(when).GetProperty("day")}: {counts.GetProperty(when).GetProperty("members")}, perhaps {counts.GetProperty(when).GetProperty("perhapsMore")} more";
        On(answer, "start").Should().Be($"{firstOfMonth.AddMonths(-2):yyyy-MM-dd}: 3, perhaps 1 more", "one who is still here, and two who left since");
        On(answer, "end").Should().Be($"{Named(0)}: 4, perhaps 0 more");
        Said("beginLater").Should().Be($"{firstOfMonth:yyyy-MM-dd} 1", "who has not begun is no member yet");
        On(await LookAsync(owner, new { what = "counts", from = Month(-2).ToString("O"), to = $"{firstOfMonth.AddMonths(-1).AddDays(-1):yyyy-MM-dd}" }), "end")
            .Should().Be($"{firstOfMonth.AddMonths(-1).AddDays(-1):yyyy-MM-dd}: 4, perhaps 1 more", "on the last day of the period, also of one that is over");
        (await LookAsync(owner, new { what = "counts" })).GetProperty("months").GetArrayLength().Should().Be(12);
        await (await owner.PostAsync("/api/assistant/look/club", Body(new { what = "counts", from = "2010-01-01" }))).ShouldSayAsync(HttpStatusCode.BadRequest, "three years");
    }

    // ── what is asked, by whom, and what never comes back ────────────────────

    [Theory]
    [InlineData("""{ "what": "parties" }""", "unknown_choice", "Renewals")]
    [InlineData("""{ }""", "unknown_choice", "Renewals")]
    [InlineData("""{ "what": "events", "state": "hot" }""", "unknown_choice", "Draft, Published, Cancelled, Completed")]
    [InlineData("""{ "what": "bookings", "state": "gone" }""", "unknown_choice", "Checked in")]
    [InlineData("""{ "what": "bookings", "space": "Moon" }""", "unknown_choice", "There is: Boardroom.")]
    [InlineData("""{ "what": "bookings", "cancelled": true, "state": "Confirmed" }""", "invalid", "takes no other state")]
    [InlineData("""{ "what": "events", "cancelled": true }""", "invalid", "\"events\" does not take \"cancelled\"")]
    [InlineData("""{ "what": "free", "space": "Moon" }""", "unknown_choice", "There is: Boardroom.")]
    [InlineData("""{ "what": "renewals", "stage": "hot" }""", "unknown_choice", "At risk")]
    [InlineData("""{ "what": "applications", "state": "hot" }""", "unknown_choice", "To decide, Submitted, Under review, Approved, Rejected, Waitlisted")]
    [InlineData("""{ "what": "not_seen", "since": "last month" }""", "invalid", "\"since\" is a day")]
    [InlineData("""{ "what": "not_seen", "since": "2090-01-01" }""", "invalid", "a day that is over")]
    [InlineData("""{ "what": "not_seen", "from": "2026-01-01" }""", "invalid", "It takes: since")]
    [InlineData("""{ "what": "anniversaries", "from": "2026-01-01", "to": "2027-06-01" }""", "invalid", "at most a year")]
    [InlineData("""{ "what": "company_memberships", "state": "hot" }""", "unknown_choice", "Active, Ended")]
    [InlineData("""{ "what": "private_events", "state": "hot" }""", "unknown_choice", "Enquiry, Confirmed, Completed, Cancelled")]
    [InlineData("""{ "what": "at_risk", "state": "hot" }""", "unknown_choice", "At risk, Watch")]
    [InlineData("""{ "what": "visits", "state": "In" }""", "invalid", "does not take \"state\"")]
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
