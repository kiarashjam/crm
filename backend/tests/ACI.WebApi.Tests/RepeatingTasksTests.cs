using System.Net;
using System.Text.Json;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>A task that repeats opens its next one when it is done, once.</summary>
public class RepeatingTasksTests
{
    private static async Task<JsonElement> Json(HttpResponseMessage res, string step)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{step} should succeed — got {(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static Task<HttpResponseMessage> SetStatusAsync(HttpClient client, Guid id, string status) =>
        client.PatchAsync($"/api/tasks/{id}/status", Body(new { status }));

    [Fact]
    public async Task CompletingAWeeklyTaskOpensNextWeeks_AndOnlyOnce()
    {
        using var factory = new CustomWebApplicationFactory();
        var (client, userId) = await SignInAsync(factory, "kia@example.ch");
        client.In(await CreateAsync(factory, userId, "Pavillon46"));
        var due = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);

        var task = await Json(await client.PostAsync("/api/tasks", Body(new { title = "Weekly pipeline review", dueDateUtc = due, recurrence = "weekly" })), "create");
        task.GetProperty("recurrence").GetString().Should().Be("weekly", "the screen has to be able to show that it repeats");
        var id = task.GetProperty("id").GetGuid();

        await Json(await SetStatusAsync(client, id, "completed"), "complete");
        await Json(await SetStatusAsync(client, id, "todo"), "reopen");
        await Json(await SetStatusAsync(client, id, "completed"), "complete again");

        var next = (await factory.Services.Read(db => db.TaskItems.Where(t => t.Title == "Weekly pipeline review" && t.Id != id).ToList()))
            .Should().ContainSingle("reopening and completing it again used to open a second copy").Subject;
        next.DueDateUtc.Should().Be(due.AddDays(7));
        next.Recurrence.Should().Be("weekly", "the series carries on");
    }

    [Fact]
    public async Task WhenSummerTimeBeginsItStaysOnItsDay()
    {
        using var factory = new CustomWebApplicationFactory();
        var (client, userId) = await SignInAsync(factory, "kia@example.ch");
        client.In(await CreateAsync(factory, userId, "The club"));

        // The last minute of a Friday in Zurich, two days before the clocks go forward.
        var task = await Json(await client.PostAsync("/api/tasks", Body(new { title = "Weekly report", dueDateUtc = new DateTime(2027, 3, 26, 22, 59, 0, DateTimeKind.Utc), recurrence = "weekly" })), "create");
        var id = task.GetProperty("id").GetGuid();
        await Json(await SetStatusAsync(client, id, "completed"), "complete");

        (await factory.Services.Read(db => db.TaskItems.Where(t => t.Title == "Weekly report" && t.Id != id).ToList())).Should().ContainSingle()
            .Which.DueDateUtc.Should().Be(new DateTime(2027, 4, 2, 21, 59, 0, DateTimeKind.Utc), "in UTC it was seven times 24 hours, which is a Saturday here");
    }

    [Fact]
    public async Task TheNextOneIsRemindedAsFarAheadAsThisOne()
    {
        using var factory = new CustomWebApplicationFactory();
        var (client, userId) = await SignInAsync(factory, "kia@example.ch");
        client.In(await CreateAsync(factory, userId, "Pavillon46"));
        var due = new DateTime(2026, 11, 2, 9, 0, 0, DateTimeKind.Utc);

        var task = await Json(await client.PostAsync("/api/tasks", Body(new
        {
            title = "Monthly board pack", dueDateUtc = due, reminderDateUtc = due.AddHours(-2), recurrence = "monthly",
        })), "create");
        var id = task.GetProperty("id").GetGuid();
        await Json(await SetStatusAsync(client, id, "completed"), "complete");

        var next = (await factory.Services.Read(db => db.TaskItems.Where(t => t.Title == "Monthly board pack" && t.Id != id).ToList())).Should().ContainSingle().Subject;
        next.ReminderDateUtc.Should().Be(due.AddMonths(1).AddHours(-2), "only the first one used to be reminded");
        next.ReminderSentAtUtc.Should().BeNull();
    }
}
