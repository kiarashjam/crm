using System.Net;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.LookWorld;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>Claude moves an application to the club one step, for whoever decides on them: never to the yes, and without the committee's notes.</summary>
public class AssistantApplicationsTests
{
    private const string Director = "membership_director";

    private sealed record World(SsoApp App, HttpClient Owner, Guid Club) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();

        public async Task<HttpClient> ClaudeForAsync(string preset) => await App.ClaudeAsync(await ColleagueAsync(App, Owner, Club, preset), Club, "change");

        /// <summary>An application of Rita Moser's, as it stands in the app.</summary>
        public async Task<Guid> ApplicationAsync(string status = "Submitted", string? notes = null, Guid? club = null)
        {
            var id = Guid.NewGuid();
            await App.ChangeAsync(db => db.ClubApplications.Add(new ClubApplication
            {
                Id = id, OrganizationId = club ?? Club, FirstName = "Rita", LastName = "Moser", Email = "rita@example.com", RequestedTier = "Gold", Status = status, ReviewerNotes = notes, SubmittedAtUtc = Now.AddDays(-9),
            }));
            return id;
        }

        public Task<ClubApplication> AsItStandsAsync(Guid id) => App.Services.Read(db => db.ClubApplications.Single(a => a.Id == id));
    }

    private static async Task<World> OpenAsync()
    {
        var app = new SsoApp().WithTheDoorOpen();
        var (owner, ownerId) = await app.SignInOwnerAsync();
        var club = await CreateAsync(app, ownerId, "Lake Club");
        await owner.LetClaudeInAsync(club);
        return new World(app, owner.In(club), club);
    }

    private static Task<HttpResponseMessage> StepAsync(HttpClient who, Guid id, object step) => who.PostAsync($"/api/assistant/applications/{id}/step", Body(step));

    [Fact]
    public async Task AnApplicationIsMoved_AndWhatIsSaidWithItStandsBelowTheCommitteesNotes()
    {
        await using var world = await OpenAsync();
        var claude = await world.ClaudeForAsync(Director);
        var id = await world.ApplicationAsync(notes: "Knows nobody");
        async Task<JsonElement> RecordAsync() => await AnswerAsync(await claude.GetAsync($"/api/assistant/look/record/applicant/{id}"));

        var review = await AnswerAsync(await StepAsync(claude, id, new { state = "under review", version = (await RecordAsync()).GetProperty("version") }));
        string.Join(" ", review.EnumerateObject().Select(p => p.Name)).Should().Be("id name state was version");
        $"{review.GetProperty("name")}: {review.GetProperty("was")}, {review.GetProperty("state")}".Should().Be("Rita Moser: Submitted, Under review");
        (await world.AsItStandsAsync(id)).ReviewerNotes.Should().Be("Knows nobody", "nothing was said with this step");

        var waits = await StepAsync(claude, id, new { state = "Waitlisted", note = "  No Gold place is free until spring ", version = review.GetProperty("version") });
        (await waits.Content.ReadAsStringAsync()).Should().NotContainAny("Knows nobody", "No Gold place", "rita@example.com");
        await AnswerAsync(await StepAsync(claude, id, new { note = "Ask her again in March" }));

        var now = await world.AsItStandsAsync(id);
        var said = $"{RegionalSettings.TodayIn(Zurich, Now):dd.MM.yyyy}, {Director}@example.com (Claude): ";
        now.ReviewerNotes.Should().Be($"Knows nobody\n{said}No Gold place is free until spring\n{said}Ask her again in March");
        (now.Status, now.ReviewedAtUtc != null, now.MemberId).Should().Be((ApplicationStatuses.Waitlisted, true, null));
        (await RecordAsync()).GetProperty("state").GetString().Should().Be("Waitlisted");
        (await world.App.Services.Read(db => db.AuditEvents.Where(e => e.EntityId == id).OrderBy(e => e.CreatedAtUtc).Select(e => $"{e.EntityType} {e.EntityLabel}, {e.ActorName}: {e.Summary}").ToList())).Should().Equal(
            $"application Rita Moser, {Director}@example.com (Claude): Moved from submitted to under review",
            $"application Rita Moser, {Director}@example.com (Claude): Moved from under review to waitlisted",
            $"application Rita Moser, {Director}@example.com (Claude): Note added");
    }

    [Fact]
    public async Task ANoIsWrittenDown_AndOpenedAgain()
    {
        await using var world = await OpenAsync();
        var claude = await world.ClaudeForAsync(Director);
        var id = await world.ApplicationAsync("UnderReview");

        await AnswerAsync(await StepAsync(claude, id, new { state = "rejected" }));
        (await StepAsync(claude, id, new { state = "waitlisted" })).StatusCode.Should().Be(HttpStatusCode.Conflict, "a no is opened again first, in the app too");
        (await AnswerAsync(await StepAsync(claude, id, new { state = "Submitted" }))).GetProperty("was").GetString().Should().Be("Rejected");

        (await world.App.Services.Read(db => db.ClubMembers.Count())).Should().Be(0);
        (await world.App.Services.Read(db => db.OutboundMessages.Count())).Should().Be(0, "the applicant is told of none of it");
    }

    [Fact]
    public async Task TheYesStaysInTheApp_AndWhatCannotBeReadIsRefused()
    {
        await using var world = await OpenAsync();
        var claude = await world.ClaudeForAsync(Director);
        var (id, full, member) = (await world.ApplicationAsync(), await world.ApplicationAsync(notes: new string('n', 1990)), await world.ApplicationAsync("Approved"));
        var elsewhere = await world.ApplicationAsync(club: Guid.NewGuid());

        await (await StepAsync(claude, id, new { state = "approved" })).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
        await (await StepAsync(claude, id, new { state = "invited" })).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "unknown_choice");
        await (await StepAsync(claude, id, new { note = "  " })).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await StepAsync(claude, id, new { note = new string('n', 501) })).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await (await StepAsync(claude, full, new { state = "rejected", note = "Not now, she says" })).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        (await StepAsync(claude, id, new { state = "rejected", reviewerNotes = "gone" })).StatusCode.Should().Be(HttpStatusCode.BadRequest, "a field it does not know");
        (await StepAsync(claude, id, new { state = "rejected", version = Guid.NewGuid() })).StatusCode.Should().Be(HttpStatusCode.Conflict, "it changed meanwhile");
        foreach (var step in new object[] { new { state = "rejected" }, new { note = "Left" } })
            (await StepAsync(claude, member, step)).StatusCode.Should().Be(HttpStatusCode.Conflict, "they are a member");
        foreach (var gone in new[] { elsewhere, Guid.NewGuid() })
            (await StepAsync(claude, gone, new { state = "rejected" })).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await world.App.Services.Read(db => db.ClubApplications.Where(a => a.Status == "Submitted").Count())).Should().Be(3, "nothing was changed");
        (await world.App.Services.Read(db => db.AuditEvents.Count(e => e.EntityType == "application"))).Should().Be(0);
    }

    [Fact]
    public async Task OnlyWhoDecidesOnApplicationsMovesThem_AndOnlyAConnectionThatMayChange()
    {
        await using var world = await OpenAsync();
        var id = await world.ApplicationAsync();

        foreach (var preset in MemberPermissions.Presets.Where(p => p.Key != "owner"))
        {
            var res = await StepAsync(await world.ClaudeForAsync(preset.Key), id, new { note = "Seen" });
            res.StatusCode.Should().Be(preset.Permissions.Contains(MemberPermissions.ClubMembers) ? HttpStatusCode.OK : HttpStatusCode.Forbidden, preset.Key);
        }
        await (await StepAsync(await world.App.ClaudeAsync(world.Owner, world.Club), id, new { note = "Seen" })).ShouldBeRefusedAsync(HttpStatusCode.Forbidden, "not_for_assistant");
    }
}
