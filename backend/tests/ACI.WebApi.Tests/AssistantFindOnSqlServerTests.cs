using System.Text.RegularExpressions;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using static ACI.WebApi.Tests.Helpers.FindWorld;

namespace ACI.WebApi.Tests;

/// <summary>
/// What Claude looks up, on a real SQL Server: that every question the other tests ask is SQL it
/// takes, and what the in-memory provider cannot show, another server of ours writing to the same
/// database and a save that waits in its transaction.
/// </summary>
public class AssistantFindOnSqlServerTests
{
    private static async Task RunAsync(Func<FindWorld, string, Task> test)
    {
        await SqlServerApp.WaitForServerAsync();
        var database = await SqlServerApp.NewDatabaseAsync();
        try
        {
            await using var world = await OpenAsync(app: SqlServerApp.Start(database));
            await test(world, database);
        }
        finally
        {
            await SqlServerApp.DropDatabaseAsync(database);
        }
    }

    private static async Task<int> FoundAsync(HttpClient client, string words, params string[] kinds) =>
        (await AskAsync(client, "search", new { words = new[] { words }, kinds })).GetProperty("counts").EnumerateObject().Sum(c => c.Value.GetInt32());

    [SqlServerFact]
    public Task ItAnswersAsItDoesInMemory() => RunAsync(async (world, _) =>
    {
        await using var inMemory = await OpenAsync();
        var record = (FindWorld w, string kind) => new { kind, id = w.Ids[kind] };
        var questions = new List<(string Address, Func<FindWorld, object> Ask)>
        {
            ("search", _ => new { words = new[] { "Keller", "Aebi", "Regatta", "harbour" }, take = 50 }),
            ("activity", _ => new { }),
            ("activity", w => new { who = w.Ben.Id, from = "2020-01-01", to = "2050-01-01", types = new[] { "note", "call", "meeting" }, words = "Keller", take = 2, page = 2 }),
            ("activity", _ => new { who = "me", direction = "inbound" }),
            ("changes", w => new { who = w.Ben.Id, from = "2020-01-01T00:00:00Z", to = "2050-01-01" }),
            ("changes", _ => new { words = "Keller membership" }),
            ("known", _ => new { people = new object[] { new { name = "Käthi Keller" }, new { emails = new[] { "KAETHI@example.com" } } } }),
        };
        questions.AddRange(new[] { "lead", "contact", "company", "deal" }.Select(kind => ("activity", (Func<FindWorld, object>)(w => new { record = record(w, kind) }))));
        questions.AddRange(new[] { "lead", "contact", "company", "deal", "task" }.Select(kind => ("changes", (Func<FindWorld, object>)(w => new { record = record(w, kind) }))));

        async Task<List<string>> AnswersAsync(FindWorld w, Func<FindWorld, HttpClient> who)
        {
            var answers = new List<string>();
            foreach (var kind in LookKinds.All) answers.Add((await w.RecordAsync(who(w), kind)).GetRawText());
            foreach (var address in new[] { "people", "choices" }) answers.Add((await ReadAsync(await who(w).GetAsync($"/api/assistant/look/{address}"))).GetRawText());
            foreach (var (address, ask) in questions) answers.Add((await AskAsync(who(w), address, ask(w))).GetRawText());
            // Two worlds have their own ids, and the history the moment each was made.
            return answers.ConvertAll(a => Regex.Replace(a, "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}|\"when\":\"[^\"]*\"(?=,\"who\":[^,]*,\"action\")", "#"));
        }

        foreach (var who in new Func<FindWorld, HttpClient>[] { w => w.Anna.Client, w => w.Ben.Client })
            foreach (var (answer, expected) in (await AnswersAsync(world, who)).Zip(await AnswersAsync(inMemory, who)))
                answer.Should().Be(expected);
    });

    [SqlServerFact]
    public Task WhatAnotherServerHidOrDeletedIsNotFoundWhileThisOneStillHasItsCopy() => RunAsync(async (world, database) =>
    {
        var deal = world.Ids["deal"];
        (await FoundAsync(world.Vera.Client, "Company membership", "deal")).Should().Be(1);
        (await FoundAsync(world.Vera.Client, "visit in January", "call")).Should().Be(1);

        await SqlServerApp.ExecuteAsync(database, $"UPDATE Deals SET IsPrivate = 1 WHERE Id = '{deal}'");
        (await FoundAsync(world.Vera.Client, "Company membership", "deal")).Should().Be(0);
        (await FoundAsync(world.Vera.Client, "visit in January", "call")).Should().Be(0, "the call was about it");

        (await FoundAsync(world.Ben.Client, Private)).Should().Be(4);
        await SqlServerApp.ExecuteAsync(database, $"UPDATE Activities SET DealId = NULL WHERE DealId = '{world.Hidden["deal"]}'; UPDATE TaskItems SET DealId = NULL WHERE DealId = '{world.Hidden["deal"]}'; UPDATE Contracts SET DealId = NULL WHERE DealId = '{world.Hidden["deal"]}'; UPDATE ClubPrivateEvents SET DealId = NULL; DELETE FROM Deals WHERE Id = '{world.Hidden["deal"]}'");
        (await FoundAsync(world.Vera.Client, Private)).Should().Be(0, "nothing in the database says any more that it was private");
    });

    [SqlServerFact]
    public Task WhatIsSavedInATransactionIsFoundOnceThatIsDone() => RunAsync(async (world, database) =>
    {
        // As the real database is set: who reads does not wait for who writes, and sees what was there before.
        await SqlServerApp.ExecuteAsync("master", $"ALTER DATABASE [{database}] SET READ_COMMITTED_SNAPSHOT ON WITH ROLLBACK IMMEDIATE");
        Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
        await using var db = world.App.Services.EveryWorkspace();
        await using var transaction = await db.Database.BeginTransactionAsync();
        db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = world.Anna.Id, OrganizationId = world.Club, Name = "Xantippe Blum", Email = "blum@example.com", Status = "New", CreatedAtUtc = Now });
        await db.SaveChangesAsync();
        (await FoundAsync(world.Anna.Client, "Xantippe Blum")).Should().Be(0);

        await transaction.CommitAsync();

        (await FoundAsync(world.Anna.Client, "Xantippe Blum")).Should().Be(1);
    });

    [SqlServerFact]
    public Task ARecordDeletedInTheAppIsGoneFromTheSearch() => RunAsync(async (world, _) =>
    {
        (await FoundAsync(world.Anna.Client, "Garage Perret")).Should().BeGreaterThan(0);

        (await world.Olivia.Client.DeleteAsync($"/api/leads/{world.Ids["lead"]}")).IsSuccessStatusCode.Should().BeTrue();

        Named(await AskAsync(world.Anna.Client, "search", new { words = new[] { "Käthi Keller" } }), "found")[0].Should().Be(("contact", world.Ids["contact"]));
        (await FoundAsync(world.Anna.Client, "call me in the morning")).Should().Be(0, "what was on the lead is on nothing now");
    });
}
