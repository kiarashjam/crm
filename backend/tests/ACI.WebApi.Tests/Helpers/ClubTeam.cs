using System.Net;
using System.Text.Json;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests.Helpers;

/// <summary>A workspace that lets Claude in: its owner, a sales rep, and somebody who may only read.</summary>
public sealed record ClubTeam(WebApplicationFactory<Program> App, Guid Org, HttpClient Owner, Guid OwnerId, HttpClient Rep, Guid RepId, HttpClient Reader)
    : IAsyncDisposable
{
    public ValueTask DisposeAsync() => App.DisposeAsync();

    public static async Task<ClubTeam> OpenAsync(WebApplicationFactory<Program>? on = null)
    {
        var app = (on ?? new SsoApp()).WithTheDoorOpen();
        var (owner, ownerId) = await app.SignInOwnerAsync();
        var (rep, repId) = await SignInAsync(app, "rep@example.com");
        var (reader, readerId) = await SignInAsync(app, "reader@example.com");
        var org = Guid.NewGuid();
        await app.ChangeAsync(db =>
        {
            db.Organizations.Add(new Organization { Id = org, Name = "Lake Club", OwnerUserId = ownerId, CreatedAtUtc = DateTime.UtcNow });
            foreach (var (id, may) in new[] { (ownerId, MemberPermissions.Owner), (repId, MemberPermissions.SalesRep), (readerId, MemberPermissions.ReadOnlyAccountant) })
                db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = org, UserId = id, Role = may.Role, PermissionPreset = may.Key, JoinedAtUtc = DateTime.UtcNow });
            foreach (var (id, name) in new[] { (ownerId, "Olga Owner"), (repId, "René Rep"), (readerId, "Rita Reader") })
                db.Users.Single(u => u.Id == id).Name = name;
        });
        await owner.LetClaudeInAsync(org);
        return new ClubTeam(app, org, owner.In(org), ownerId, rep.In(org), repId, reader.In(org));
    }

    /// <summary>The same on a real SQL Server, which has to translate every question.</summary>
    /// <param name="services">Services to put in place of the app's.</param>
    public static async Task OnSqlServerAsync(Func<ClubTeam, Task> test, Action<IServiceCollection>? services = null)
    {
        await SqlServerApp.WaitForServerAsync();
        var database = await SqlServerApp.NewDatabaseAsync();
        try
        {
            await using var team = await OpenAsync(SqlServerApp.Start(database, services: services));
            await test(team);
        }
        finally
        {
            await SqlServerApp.DropDatabaseAsync(database);
        }
    }

    /// <summary>The lead statuses that a new workspace starts with.</summary>
    public static Task StatusesAsync(ClubTeam team) => team.App.ChangeAsync(db => db.LeadStatuses.AddRange(
        LeadStatusVocabulary.Default.Select((name, order) => new LeadStatus { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = name, DisplayOrder = order })));

    /// <summary>What this person is told when they, or Claude for them, look something up.</summary>
    public static async Task<JsonElement> LookAsync(HttpClient who, string what, object question)
    {
        using var answer = await ClaudeDoor.JsonAsync(await who.PostAsync($"/api/assistant/look/{what}", Body(question)));
        return answer.RootElement.Clone();
    }

    /// <summary>The words of a refusal.</summary>
    public static async Task<string> RefusedAsync(HttpClient who, string what, object question, string errorType = "unknown_choice")
    {
        var res = await who.PostAsync($"/api/assistant/look/{what}", Body(question));
        await res.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, errorType, JsonSerializer.Serialize(question, Json));
        return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString()!;
    }
}
