using System.Text.Json;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using static ACI.WebApi.Tests.Helpers.LookWorld;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>Everything Claude looks up about the club, the news and the figures, in a club that has one of each (LookWorld.FillAsync).</summary>
public class AssistantLookTests
{
    [Fact]
    public async Task ThroughClaudesDoor_NothingClosedComesOut_AndLookingChangesNothing()
    {
        await using var app = new SsoApp().WithTheDoorOpen();
        var (owner, ownerId) = await app.SignInOwnerAsync();
        var club = await CreateAsync(app, ownerId, "Lake Club");
        await owner.LetClaudeInAsync(club);
        var questions = await FillAsync(app, owner.In(club), club);
        var claude = await app.ClaudeAsync(await ColleagueAsync(app, owner, club, "manager"), club);
        (await app.Services.Read(Everything)).Count(row => row.Contains(Closed) || row.Contains(ClosedSum)).Should().BeGreaterThan(10, "there is something to keep");
        var before = await app.Services.Read(Everything);

        foreach (var (address, question, _) in questions)
        {
            var asked = JsonSerializer.Serialize(question);
            var answer = await AnswerAsync(await claude.PostAsync(address, Body(question)));
            answer.GetRawText().WithoutRandomDigits().Should().NotContainAny([Closed, ClosedSum], asked);
            Names(answer).Where(name => Words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase))).Should().BeEmpty(asked);
        }

        (await app.Services.Read(Everything)).Should().Equal(before);
    }

    /// <summary>What a field with something closed in it would be called.</summary>
    private static readonly string[] Words = ["mail", "phone", "address", "note", "balance", "owe", "charge", "paid", "dues", "score", "factor", "revenue"];

    private static IEnumerable<string> Names(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().SelectMany(p => Names(p.Value).Prepend(p.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(Names),
        _ => [],
    };

    /// <summary>Every row of every table, as text.</summary>
    private static List<string> Everything(AppDbContext db)
    {
        var set = typeof(DbContext).GetMethod(nameof(DbContext.Set), Type.EmptyTypes)!;
        return db.Model.GetEntityTypes().Where(type => !type.IsOwned() && !type.HasSharedClrType)
            .SelectMany(type => ((IQueryable<object>)set.MakeGenericMethod(type.ClrType).Invoke(db, null)!).AsEnumerable())
            .Select(row => $"{row.GetType().Name} {string.Join(' ', db.Entry(row).Properties.Select(p => p.CurrentValue))}").Order().ToList();
    }

    /// <summary>The queries are SQL Server's to run, and the tests beside this one run in memory.</summary>
    [SqlServerFact]
    public async Task EveryQuestionIsAnsweredOnSqlServer()
    {
        await SqlServerApp.WaitForServerAsync();
        var database = await SqlServerApp.NewDatabaseAsync();
        try
        {
            await using var app = SqlServerApp.Start(database);
            var (owner, _) = await SignInAsync(app, "owner@example.com");
            var club = await IdAsync(owner.PostAsync("/api/organizations", Body(new { name = "Lake Club" })));
            foreach (var (address, question, _) in await FillAsync(app, owner.In(club), club))
            {
                var answer = await AnswerAsync(await owner.PostAsync(address, Body(question)));
                if (answer.TryGetProperty("total", out var total)) total.GetInt32().Should().BeGreaterThan(0, JsonSerializer.Serialize(question));
            }
        }
        finally
        {
            await SqlServerApp.DropDatabaseAsync(database);
        }
    }
}
