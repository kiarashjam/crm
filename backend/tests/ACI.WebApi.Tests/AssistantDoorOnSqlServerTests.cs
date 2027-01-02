using System.Net;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Services.SignIn;
using ACI.WebApi.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.ClaudeDoor;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// The door for Claude on a real SQL Server, for what the in-memory provider cannot show: one
/// code sent by several requests at once, a Disconnect while a code is traded, the end of a key
/// while a session is opened with it, a check that finds no table, and the SQL of the member lookup.
/// </summary>
public class AssistantDoorOnSqlServerTests
{
    private static async Task RunAsync(Func<SqlServerApp, string, HttpClient, Guid, Task> test, TimeProvider? clock = null)
    {
        await SqlServerApp.WaitForServerAsync();
        var database = await SqlServerApp.NewDatabaseAsync();
        try
        {
            using var app = SqlServerApp.Start(database, services: services => services.AddSingleton(clock ?? TimeProvider.System)).WithTheDoorOpen();
            var (owner, _) = await app.SignInOwnerAsync();
            using var created = await JsonAsync(await owner.PostAsync("/api/organizations", Body(new { name = "Lake Club" })));
            var club = created.RootElement.GetProperty("id").GetGuid();
            await owner.LetClaudeInAsync(club);
            await test(app, database, owner.In(club), club);
        }
        finally
        {
            await SqlServerApp.DropDatabaseAsync(database);
        }
    }

    [SqlServerFact]
    public Task ACodeSentByManyAtOnceGivesOneKeyForEachWorkspace() => RunAsync(async (app, _, owner, club) =>
    {
        using var created = await JsonAsync(await owner.PostAsync("/api/organizations", Body(new { name = "Hill Club" })));
        var other = created.RootElement.GetProperty("id").GetGuid();
        await owner.LetClaudeInAsync(other);
        // Rounds, because which request wins, and whether the others lose by waiting or in a
        // deadlock, is a matter of luck.
        for (var round = 1; round <= 20; round++)
        {
            var code = await owner.CodeAsync([club, other]);

            var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => app.TradeAsync(code))));

            answers.Select(a => a.StatusCode).Order().Should().Equal(
                [HttpStatusCode.OK, .. Enumerable.Repeat(HttpStatusCode.BadRequest, 7)], $"round {round}");
            (await app.Services.Read(db => db.AssistantConnections.Count())).Should().Be(2 * round);
        }
    });

    [SqlServerFact]
    public async Task ADisconnectWhileACodeIsTradedLeavesNoConnection()
    {
        var clock = new ShiftedClock();
        await RunAsync(async (app, _, owner, club) =>
        {
            var me = await app.Services.Read(db => db.Users.Single().Id);
            async Task WithConnectionsAsync(Func<AssistantConnections, Task> work)
            {
                using var scope = app.Services.CreateScope();
                await work(scope.ServiceProvider.GetRequiredService<AssistantConnections>());
            }
            Task TradeAsync(string code) => WithConnectionsAsync(connections => connections.ConnectAsync(new ConnectAssistantRequest(code, Verifier)));
            Task DisconnectAsync() => WithConnectionsAsync(connections => connections.EndAllAsync(me));
            async Task NothingIsLeftAsync(string because)
            {
                (await app.Services.Read(db => db.AssistantConnections.Count(c => c.EndedAtUtc == null))).Should().Be(0, because);
                (await app.Services.Read(db => db.AuthChallenges.Count(c => c.Purpose == AuthChallengePurposes.AssistantCode))).Should().Be(0, because);
            }

            // Each of them reads, looks at the clock, and saves. The other one runs in between, from beginning to end.
            var code = await owner.CodeAsync(club);
            clock.Meanwhile = () => DisconnectAsync().GetAwaiter().GetResult();
            await TradeAsync(code);
            await NothingIsLeftAsync("the code was gone when the trade saved");

            code = await owner.CodeAsync(club);
            clock.Meanwhile = () => TradeAsync(code).GetAwaiter().GetResult();
            await DisconnectAsync();
            await NothingIsLeftAsync("the code had become a connection when Disconnect saved");

            // And as it comes.
            for (var round = 1; round <= 20; round++)
            {
                code = await owner.CodeAsync(club);
                await Task.WhenAll(Task.Run(() => TradeAsync(code)), Task.Run(DisconnectAsync));
                await NothingIsLeftAsync($"round {round}");
            }
        }, clock);
    }

    [SqlServerFact]
    public async Task AKeyEndsItsOwnConnection_AlsoWhileASessionIsOpenedWithIt()
    {
        var clock = new ShiftedClock();
        await RunAsync(async (app, _, owner, club) =>
        {
            using var created = await JsonAsync(await owner.PostAsync("/api/organizations", Body(new { name = "Hill Club" })));
            var other = created.RootElement.GetProperty("id").GetGuid();
            await owner.LetClaudeInAsync(other);
            var keys = await app.KeysAsync(owner, [club, other]);
            async Task EndAsync(string key) => (await app.EndAsync(key)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            async Task StandingAsync(params Guid[] workspaces) =>
                (await app.Services.Read(db => db.AssistantConnections.Where(c => c.EndedAtUtc == null).Select(c => c.OrganizationId).ToList())).Should().BeEquivalentTo(workspaces);

            await EndAsync("a key nobody was given");
            await StandingAsync(club, other);

            // Opening looks at the clock, reads the connection, looks again, and saves when it was last used. It ends in between.
            clock.Meanwhile = () => clock.Meanwhile = () => Task.Run(() => EndAsync(keys[club])).GetAwaiter().GetResult();
            using (var scope = app.Services.CreateScope())
                (await scope.ServiceProvider.GetRequiredService<AssistantConnections>().OpenSessionAsync(new OpenAssistantSessionRequest(keys[club], "read")))
                    .IsSuccess.Should().BeTrue("it had read the connection already");
            await StandingAsync(other);
            await (await app.OpenAsync(keys[club])).ShouldBeRefusedAsync(HttpStatusCode.Unauthorized, "connection_ended");

            await EndAsync(keys[club]);
            await StandingAsync(other);
            (await (await app.ClaudeAsync(keys[other])).GetAsync("/api/tasks")).StatusCode.Should().Be(HttpStatusCode.OK);
        }, clock);
    }

    [SqlServerFact]
    public Task WhenTheConnectionCannotBeChecked_TheRequestIsRefused() => RunAsync(async (app, database, owner, club) =>
    {
        var claude = await app.ClaudeAsync(owner, club);
        (await claude.GetAsync("/api/tasks")).StatusCode.Should().Be(HttpStatusCode.OK);

        await SqlServerApp.ExecuteAsync(database, "EXEC sp_rename 'dbo.AssistantConnections', 'AssistantConnectionsElsewhere'");

        (await claude.GetAsync("/api/tasks")).StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await owner.GetAsync("/api/tasks")).StatusCode.Should().Be(HttpStatusCode.OK, "a person's own session is not checked against it");
    });
}
