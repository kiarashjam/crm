using System.Globalization;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using Microsoft.AspNetCore.Mvc.Testing;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests.Helpers;

/// <summary>A club, its people and its days, for the tests of what Claude looks up (AssistantClubTests, AssistantNewsTests).</summary>
public static class LookWorld
{
    public static readonly TimeZoneInfo Zurich = RegionalSettings.ZoneOf(RegionalSettings.DefaultTimeZone);
    public static readonly DateTime Now = DateTime.UtcNow;

    /// <summary>A day of the club's, some days from today, at an hour of its clock; the hour that is left out when the clocks go forward is the next one.</summary>
    public static DateTime Day(int daysOn, double hours = 0)
    {
        var at = RegionalSettings.TodayIn(Zurich, Now).AddDays(daysOn).ToDateTime(TimeOnly.MinValue).AddHours(hours);
        return TimeZoneInfo.ConvertTimeToUtc(Zurich.IsInvalidTime(at) ? at.AddHours(1) : at, Zurich);
    }

    public static string Named(int daysOn) => RegionalSettings.TodayIn(Zurich, Now).AddDays(daysOn).ToString("yyyy-MM-dd");

    /// <summary>The same day as Claude is told it: "Tue 5 Jan".</summary>
    public static string Said(int daysOn) => Day(daysOn, 12).ToString("ddd d MMM", CultureInfo.InvariantCulture);

    public static async Task<JsonElement> AnswerAsync(HttpResponseMessage res)
    {
        using var answer = await ClaudeDoor.JsonAsync(res);
        return answer.RootElement.Clone();
    }

    public static async Task<Guid> IdAsync(Task<HttpResponseMessage> made) => (await AnswerAsync(await made)).GetProperty("id").GetGuid();

    public static List<JsonElement> Items(JsonElement answer) => answer.GetProperty("items").EnumerateArray().ToList();

    public static async Task<(HttpClient Owner, Guid Id)> ClubAsync(CustomWebApplicationFactory app)
    {
        var (owner, userId) = await SignInAsync(app, "owner@example.com");
        var club = await CreateAsync(app, userId, "Lake Club");
        return (owner.In(club), club);
    }

    public static async Task<HttpClient> ColleagueAsync(CustomWebApplicationFactory app, HttpClient owner, Guid club, string preset)
    {
        var (colleague, userId) = await SignInAsync(app, $"{preset}@example.com");
        await AddMemberAsync(app, club, userId, OrgMemberRole.Member);
        await AnswerAsync(await owner.PutAsync($"/api/organizations/{club}/members/{userId}/permissions", Body(new { preset })));
        return colleague.In(club);
    }

    /// <summary>A member who joined on this day four years ago, which a 29 February has too.</summary>
    public static Task<Guid> MemberAsync(HttpClient owner, string first, DateTime? renews = null) => IdAsync(owner.PostAsync("/api/members", Body(new
    {
        firstName = first, lastName = "Keller", email = $"{first.ToLowerInvariant()}@example.com", tier = "Gold", status = "Active",
        joinedAtUtc = Now.AddYears(-4), renewsAtUtc = renews ?? Now.AddDays(300), duesAmount = 777,
    })));

    public static Task<Guid> SpaceAsync(HttpClient owner, string name, int capacity, string mode = "Exclusive", decimal deposit = 0, bool active = true) =>
        IdAsync(owner.PostAsync("/api/resources", Body(new { name, kind = "Meeting", capacity, bookingMode = mode, depositAmount = deposit, active })));

    public static Task<HttpResponseMessage> BookAsync(HttpClient person, Guid space, DateTime start, DateTime end, int people = 1, Guid? member = null, string status = "Confirmed") =>
        person.PostAsync("/api/reservations", Body(new
        {
            resourceId = space, memberId = member, memberName = member == null ? "Guest" : null, partySize = people, startAtUtc = start, endAtUtc = end, status,
            memberEmail = member == null ? "guest@example.com" : null, notes = "allergic to the desk's jokes",
        }));

    /// <summary>A word, and a sum, in everything Claude is never told: notes, reasons, money, and how to reach somebody.</summary>
    public const string Closed = "hush";
    public const string ClosedSum = "4711";

    /// <summary>
    /// One of everything Claude is told about: a member who books, signs up, comes and is about to renew, an applicant,
    /// a company's seats, a private event, and a lead and a deal that were lost. Everything else about them is <see cref="Closed"/>.
    /// </summary>
    public static async Task<IReadOnlyList<(string Address, object Question, string Fields)>> FillAsync(WebApplicationFactory<Program> app, HttpClient owner, Guid club)
    {
        const string mail = Closed + "@example.com";
        var anna = await IdAsync(owner.PostAsync("/api/members", Body(new
        {
            firstName = "Anna", lastName = "Keller", email = "anna." + mail, tier = "Gold", status = "Active", joinedAtUtc = Now.AddDays(-40), renewsAtUtc = Now.AddDays(20), duesAmount = 4711, notes = Closed,
        })));
        var (library, salon) = (await SpaceAsync(owner, "Library", 8, deposit: 25), await SpaceAsync(owner, "Salon", 80));
        await AnswerAsync(await BookAsync(owner, library, Day(1, 10), Day(1, 12), 2, anna));
        await AnswerAsync(await owner.PutAsync($"/api/reservations/{await IdAsync(BookAsync(owner, salon, Day(1, 14), Day(1, 15)))}", Body(new { status = "Cancelled" })));
        var gala = await IdAsync(owner.PostAsync("/api/events", Body(new { name = "Gala", location = "In the Salon", startAtUtc = Day(5, 18), endAtUtc = Day(5, 21), capacity = 1, memberPrice = 40, status = "Published" })));
        await AnswerAsync(await owner.PostAsync($"/api/events/{gala}/attendees", Body(new { memberId = anna })));
        await AnswerAsync(await owner.PostAsync($"/api/events/{gala}/attendees", Body(new { memberName = "Tom", email = mail, ticketTier = "Guest", hostMemberId = anna })));
        await AnswerAsync(await owner.PostAsync("/api/applications", Body(new
        {
            firstName = "Paul", lastName = "Moser", email = "paul." + mail, requestedTier = "Gold", reasonForJoining = Closed, proposerMemberId = anna,
        })));
        await AnswerAsync(await owner.PostAsync("/api/custom-fields/presets/interests", null));
        (await owner.PutAsync("/api/custom-fields/values", Body(new { entityType = "member", recordId = anna, values = new { interests = new[] { "Wine" } } }))).EnsureSuccessStatusCode();
        var company = await IdAsync(owner.PostAsync("/api/companies", Body(new { name = "Acme" })));
        var seats = await IdAsync(owner.PostAsync("/api/corporate-memberships", Body(new
        {
            companyId = company, name = "Seats", seats = 3, startsAtUtc = Day(-30), termMonths = 12, billingEmail = mail, notes = Closed,
        })));
        await AnswerAsync(await owner.PostAsync($"/api/corporate-memberships/{seats}/nominees", Body(new { memberId = await MemberAsync(owner, "Beat") })));
        var party = await IdAsync(owner.PostAsync("/api/private-events", Body(new
        {
            title = "Party", companyId = company, startAtUtc = Day(9, 18), endAtUtc = Day(9, 23), guestCount = 40, resourceIds = new[] { salon }, notes = Closed,
            lines = new[] { new { name = "Dinner", quantity = 1, unitPrice = 4711 } },
        })));
        await AnswerAsync(await owner.PostAsync($"/api/private-events/{party}/guests", Body(new { name = "Tom", email = mail })));
        await app.ChangeAsync(db =>
        {
            var me = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            db.ClubReservations.Single(b => b.MemberId == anna).Notes = Closed;
            db.ClubCharges.Add(new ClubCharge { Id = Guid.NewGuid(), OrganizationId = club, MemberId = anna, MemberName = "Anna Keller", Description = Closed, Amount = 4711, PostedAtUtc = Now, DueAtUtc = Now, CreatedAtUtc = Now });
            db.ClubMemberRisks.Add(new ClubMemberRisk
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = anna, Score = 71, Level = "at_risk", ComputedAtUtc = Now, FactorsJson = $$"""[{"key":"overdue","label":"{{Closed}}","points":40}]""",
            });
            db.ClubRenewals.Add(new ClubRenewal
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = anna, Source = "membership", EndsAtUtc = db.ClubMembers.Single(m => m.Id == anna).RenewsAtUtc, Stage = "contacted", StageSetAtUtc = Now, Note = Closed,
            });
            db.ClubVisits.Add(new ClubVisit
            {
                Id = Guid.NewGuid(), OrganizationId = club, MemberId = anna, MemberName = "Anna Keller", MemberTier = "Gold", Venue = "Lounge", VisitedAtUtc = Now, GuestCount = 1, Notes = Closed,
            });
            db.Leads.Add(new Lead
            {
                Id = Guid.NewGuid(), OrganizationId = club, UserId = me, Name = "Nora", Email = "nora." + mail, Description = Closed, Status = "Lost", CreatedAtUtc = Now,
                PipelineState = """{ "outreachStatus": "contacted", "contactOutcome": "not_interested", "dropoutReason": "other", "dropoutReasonOther": "Moved away" }""",
            });
            db.Deals.Add(new Deal
            {
                Id = Guid.NewGuid(), OrganizationId = club, UserId = me, Name = "Villa", Value = "900", Amount = 900, Currency = "CHF", IsWon = false, ClosedReason = "Too far away", Description = Closed, CreatedAtUtc = Now, ClosedAtUtc = Now,
            });
        });

        const string look = "/api/assistant/look/", page = "total page", groups = " groups.key groups.count", period = " from to",
            eventFields = "id name state starts ends location openTo seats taken seatsLeft waiting memberPrice guestPrice currency";
        static string Each(string within, string fields) => " " + string.Join(" ", fields.Split(' ').Select(f => within + f));
        return
        [
            (look + "club", new { what = "events" }, page + groups + period + Each("items.", eventFields)),
            (look + "club", new { what = "event", id = gala }, page + " about expected withoutName invited" + groups + Each("event.", eventFields + " locationHolds") + Each("items.", "id name memberId state broughtBy broughtById since waitingPlace reachable")),
            (look + "club", new { what = "spaces" }, page + Each("items.", "id name kind holds shared takesBookings deposit noShowFee currency about")),
            (look + "club", new { what = "free", people = 20, day = Named(1) }, page + " people minutes" + period + Each("items.", "spaceId space kind from to holds deposit currency") + Each("notFree.", "spaceId space why")),
            (look + "club", new { what = "free", space = "library", day = Named(1) }, page + Each("items.before.", "name people from to state") + Each("items.after.", "name people from to state") + " items.taken items.seatsLeft"),
            (look + "club", new { what = "bookings" }, page + " mayChange daysHaveAll" + groups + period + Each("items.", "id spaceId space memberId name privateEventId people starts ends state madeBy made cancelledAt cancelledBy version")),
            (look + "club", new { what = "bookings", cancelled = true, from = Named(0), to = Named(0) }, page + period + Each("items.", "id name starts state cancelledAt cancelledBy")),
            (look + "club", new { what = "bookings", from = Named(0), to = Named(10) }, page + Each("days.", "day morning lunch dinner notConfirmed elsewhere.key elsewhere.count") + Each("days.events.", "name starts ends people waiting private state")),
            (look + "club", new { what = "renewals" }, page + groups + period + Each("items.", "memberId name tier memberState source subscriptionId subscription ends endsAtUtc daysLeft renewedUntil stage setByHand markedBy markedAt owner lastContact lastContactIs remarkWritten version")),
            (look + "club", new { what = "at_risk" }, page + Each("items.", "memberId name level tier lastVisit cameSince renews")),
            (look + "club", new { what = "not_seen", since = Named(-60) }, page + groups + " from" + Each("items.", "memberId name tier joined lastVisit cameSince renews")),
            (look + "club", new { what = "anniversaries" }, page + period + Each("items.", "memberId name tier on years")),
            (look + "club", new { what = "applications" }, page + " toDecide mayDecide" + groups + Each("items.", "id name tier state submitted decided waitingDays proposer seconder referredBy leadId contactId memberId fromOutside")),
            (look + "club", new { what = "visits" }, page + groups + period + Each("items.", "memberId name tier venue when guests")),
            (look + "club", new { what = "visits", member = anna }, "cameSince"),
            (look + "club", new { what = "circles" }, page + Each("items.", "name family members newThisMonth engaged eventsHeld")),
            (look + "club", new { what = "circles", circle = "Wine" }, page + Each("items.", "memberId name tier lastVisit cameSince")),
            (look + "club", new { what = "company_memberships" }, page + groups + Each("items.", "id companyId company name state seats seatsTaken members since ends renews feeEntered whyWritten remarkWritten") + Each("items.members.", "memberId name")),
            (look + "club", new { what = "private_events" }, page + " mayChange" + groups + period + Each("items.", "id title state starts ends for companyId contactId people spaces named arrived holds holdsInOne menuEntered depositAsked remarkWritten")),
            (look + "club", new { what = "counts" }, "from to start.day start.members start.perhapsMore end.day end.members end.perhapsMore beginLater members.key members.count activeByTier.key activeByTier.count months.month months.joined months.left leftUnknownWhen"
                + Each("events.", "events limitedEvents capacity seatsTaken fillRate ended checkedIn noShows notMarked noShowRate") + " visits.checkIns visits.byVenue.name visits.byVenue.count"),
            (look + "news", new { since = Named(0) }, "since until counts.new_bookings counts.deals_lost mine.new_bookings" + Each("items.", "when what kind id title detail who fromOutside text") + Each("own.", "when what kind id title detail who fromOutside")),
            (look + "colleague", new { from = Named(-1) }, "who.id who.name from to" + Each("items.", "what count sum latest.when latest.kind latest.id latest.title latest.detail")),
            (look + "recap", new { every = "day", from = Named(0) }, "every from to beforeFrom beforeTo stillRunning openLeads.key openLeads.count newMembers.now newMembers.before"
                + Each("sales.", "newLeads.now newLeads.before sources otherSources referred referrers lost invitations meetingsBooked meetingsHeld meetingsCancelled contractsSent contractsSigned deposits depositAmounts converted won wonValue wonWithoutValue")
                + Each("club.", "visits.now events.now attendance.now atRiskNow renewalsDue")),
            (look + "reasons", new { of = "leads", from = Named(0), groupBy = "step" }, "of from to total withoutReason withoutReasonSum groups.key groups.count groups.withoutReason groups.items.reason groups.id moreGroups" + Each("items.", "reason byUs count said")),
            (look + "reasons", new { of = "deals", from = Named(0), groupBy = "month" }, "total sum.CHF withoutAmount groups.key groups.sum.CHF items.reason items.sum.CHF"),
        ];
    }
}
