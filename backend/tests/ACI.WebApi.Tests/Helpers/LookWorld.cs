using System.Globalization;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Enums;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests.Helpers;

/// <summary>A club, its people and its days, for the tests of what Claude looks up (AssistantClubTests, AssistantNewsTests).</summary>
public static class LookWorld
{
    public static readonly TimeZoneInfo Zurich = RegionalSettings.ZoneOf(RegionalSettings.DefaultTimeZone);
    public static readonly DateTime Now = DateTime.UtcNow;

    /// <summary>A day of the club's, some days from today, at an hour of its clock.</summary>
    public static DateTime Day(int daysOn, double hours = 0) =>
        TimeZoneInfo.ConvertTimeToUtc(RegionalSettings.TodayIn(Zurich, Now).AddDays(daysOn).ToDateTime(TimeOnly.MinValue).AddHours(hours), Zurich);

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

    public static Task<Guid> MemberAsync(HttpClient owner, string first, DateTime? renews = null) => IdAsync(owner.PostAsync("/api/members", Body(new
    {
        firstName = first, lastName = "Keller", email = $"{first.ToLowerInvariant()}@example.com", tier = "Gold", status = "Active",
        joinedAtUtc = Now.AddYears(-2), renewsAtUtc = renews ?? Now.AddDays(300), duesAmount = 777,
    })));

    public static Task<Guid> SpaceAsync(HttpClient owner, string name, int capacity, string mode = "Exclusive", decimal deposit = 0, bool active = true) =>
        IdAsync(owner.PostAsync("/api/resources", Body(new { name, kind = "Meeting", capacity, bookingMode = mode, depositAmount = deposit, active })));

    public static Task<HttpResponseMessage> BookAsync(HttpClient person, Guid space, DateTime start, DateTime end, int people = 1, Guid? member = null, string status = "Confirmed") =>
        person.PostAsync("/api/reservations", Body(new
        {
            resourceId = space, memberId = member, memberName = member == null ? "Guest" : null, partySize = people, startAtUtc = start, endAtUtc = end, status,
            memberEmail = member == null ? "guest@example.com" : null, notes = "allergic to the desk's jokes",
        }));
}
