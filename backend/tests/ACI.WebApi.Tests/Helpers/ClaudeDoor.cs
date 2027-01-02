using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ACI.Application.Configuration;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Services.SignIn;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests.Helpers;

/// <summary>
/// The door for Claude as the three who use it do: the person on /connect-claude, Claude's side
/// with the code and the key, and Claude with the session it opened.
/// </summary>
public static class ClaudeDoor
{
    public const string Hub = "https://claude.example.com";

    /// <summary>Who runs the platform here, and so may let Claude into the workspaces they manage.</summary>
    public const string Owner = "owner@example.com";

    /// <summary>What only Claude's side knows until it trades the code; the page's address holds its hash.</summary>
    public const string Verifier = "a-verifier-that-only-claudes-side-knows-0001";

    public static readonly string Challenge = SingleSignOnService.S256(Verifier);

    /// <summary>The two settings of a running app, which a test may change under it.</summary>
    public static AssistantDoorOptions Door(this WebApplicationFactory<Program> app) =>
        app.Services.GetRequiredService<IOptions<AssistantDoorOptions>>().Value;

    /// <summary>Opens the server to Claude, for changes too, and has <see cref="Owner"/> run the platform.</summary>
    public static T WithTheDoorOpen<T>(this T app) where T : WebApplicationFactory<Program>
    {
        app.Door().HubUrl = Hub;
        app.Door().Changes = true;
        app.Services.GetRequiredService<IOptionsMonitor<PlatformSettings>>().CurrentValue.AdminEmails = Owner;
        return app;
    }

    /// <summary>The server started again on the same data with another secret for its sessions, as an owner does after a leak.</summary>
    public static WebApplicationFactory<Program> WithAnotherSessionSecret(this WebApplicationFactory<Program> app)
    {
        var data = app.Services.CreateScope().ServiceProvider.GetRequiredService<DbContextOptions<AppDbContext>>();
        return app.WithWebHostBuilder(host => host
            .UseSetting("Jwt:SecretKey", "another-secret-of-more-than-32-characters")
            .ConfigureTestServices(services => services.Replace(ServiceDescriptor.Singleton(data)))).WithTheDoorOpen();
    }

    /// <summary><see cref="Owner"/>, who has confirmed the address: before that it proves nothing.</summary>
    public static async Task<(HttpClient Client, Guid UserId)> SignInOwnerAsync(this WebApplicationFactory<Program> app)
    {
        var owner = await SignInAsync(app, Owner);
        await app.ChangeAsync(db => db.Users.Single(u => u.Id == owner.UserId).EmailVerifiedAtUtc = DateTime.UtcNow);
        return owner;
    }

    /// <summary>Turns "Claude for the team" on, as the workspace's settings do.</summary>
    public static async Task LetClaudeInAsync(this HttpClient owner, Guid workspace, bool on = true)
    {
        var res = await owner.PutAsync($"/api/organizations/{workspace}/claude", Body(new { on }));
        res.StatusCode.Should().Be(HttpStatusCode.NoContent, await res.Content.ReadAsStringAsync());
    }

    public static Task<HttpResponseMessage> AllowAsync(this HttpClient person, Guid workspace, string access = "read") => person.AllowAsync([workspace], access);

    public static Task<HttpResponseMessage> AllowAsync(this HttpClient person, Guid[] workspaces, string access = "read") =>
        person.PostAsync("/api/assistant/allow", Body(new { challenge = Challenge, access, places = workspaces }));

    /// <summary>"Allow", and the code in the address the browser is then sent to.</summary>
    public static Task<string> CodeAsync(this HttpClient person, Guid workspace, string access = "read") => person.CodeAsync([workspace], access);

    public static async Task<string> CodeAsync(this HttpClient person, Guid[] workspaces, string access = "read")
    {
        using var allowed = await JsonAsync(await person.AllowAsync(workspaces, access));
        var address = allowed.RootElement.GetProperty("continueTo").GetString()!;
        address.Should().StartWith($"{Hub}/connect/back/crm?code=");
        return address[(address.IndexOf('=') + 1)..];
    }

    public static Task<HttpResponseMessage> TradeAsync(this WebApplicationFactory<Program> app, string code, string verifier = Verifier) =>
        app.CreateClient().PostAsync("/api/assistant/connect", Body(new { code, verifier }));

    /// <summary>A new connection's key: "Allow", then the code traded.</summary>
    public static async Task<string> KeyAsync(this WebApplicationFactory<Program> app, HttpClient person, Guid workspace, string access = "read") =>
        (await app.KeysAsync(person, [workspace], access)).Single().Value;

    /// <summary>The key for each of several workspaces, allowed with one press.</summary>
    public static async Task<Dictionary<Guid, string>> KeysAsync(this WebApplicationFactory<Program> app, HttpClient person, Guid[] workspaces, string access = "read")
    {
        using var connected = await JsonAsync(await app.TradeAsync(await person.CodeAsync(workspaces, access)));
        return KeysIn(connected);
    }

    /// <summary>What the trade of a code gives: a key for each workspace.</summary>
    public static Dictionary<Guid, string> KeysIn(JsonDocument connected) => connected.RootElement.GetProperty("keys").EnumerateArray()
        .ToDictionary(one => one.GetProperty("place").GetProperty("id").GetGuid(), one => one.GetProperty("key").GetString()!);

    public static Task<HttpResponseMessage> OpenAsync(this WebApplicationFactory<Program> app, string key, string access = "read") =>
        app.CreateClient().PostAsync("/api/assistant/session", Body(new { key, access }));

    /// <summary>Claude's side ends the connection of <paramref name="key"/>.</summary>
    public static Task<HttpResponseMessage> EndAsync(this WebApplicationFactory<Program> app, string key) =>
        app.CreateClient().PostAsync("/api/assistant/end", Body(new { key }));

    /// <summary>Claude, in a session opened with <paramref name="key"/>.</summary>
    public static async Task<HttpClient> ClaudeAsync(this WebApplicationFactory<Program> app, string key, string access = "read")
    {
        using var session = await JsonAsync(await app.OpenAsync(key, access));
        return app.Bearer(session.RootElement.GetProperty("token").GetString()!);
    }

    /// <summary>Claude, connected by <paramref name="person"/> to one workspace: the whole way in one step.</summary>
    public static async Task<HttpClient> ClaudeAsync(this WebApplicationFactory<Program> app, HttpClient person, Guid workspace, string access = "read") =>
        await app.ClaudeAsync(await app.KeyAsync(person, workspace, access), access);

    /// <summary>A session of the person's own that began with <paramref name="method"/>, as the server issues it.</summary>
    public static async Task<HttpClient> SessionOfAsync(this WebApplicationFactory<Program> app, Guid userId, string method)
    {
        using var scope = app.Services.CreateScope();
        var user = (await scope.ServiceProvider.GetRequiredService<AppDbContext>().Users.FindAsync(userId))!;
        return app.Bearer(scope.ServiceProvider.GetRequiredService<ITokenService>().GenerateToken(user, method));
    }

    /// <summary>Changes what is saved, in every workspace.</summary>
    public static async Task ChangeAsync(this WebApplicationFactory<Program> app, Action<AppDbContext> change)
    {
        await using var db = app.Services.EveryWorkspace();
        change(db);
        await db.SaveChangesAsync();
    }

    public static async Task<JsonDocument> JsonAsync(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.IsSuccessStatusCode.Should().BeTrue($"{(int)res.StatusCode} {body}");
        return JsonDocument.Parse(body);
    }

    /// <summary>The refusal, and the errorType Claude's side acts on.</summary>
    public static async Task ShouldBeRefusedAsync(this HttpResponseMessage res, HttpStatusCode status, string errorType, string because = "")
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(status, $"{because} {body}");
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("errorType").GetString().Should().Be(errorType, because);
    }

    /// <summary>The answer for what belongs to a module that is off: which one that is, and that somebody can turn it on again.</summary>
    public static async Task ShouldSayItIsOffAsync(this HttpResponseMessage res, string module, string because = "")
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{because} {body}");
        using var problem = JsonDocument.Parse(body);
        (problem.RootElement.GetProperty("errorCode").GetString(), problem.RootElement.GetProperty("detail").GetString()).Should().Be(("Module.Off", WorkspaceModules.Refusal(module)), because);
    }

    /// <summary>A refusal's words, where Claude's side looks for them.</summary>
    public static async Task ShouldSayAsync(this HttpResponseMessage res, HttpStatusCode status, string words)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(status, body);
        using var problem = JsonDocument.Parse(body);
        problem.RootElement.GetProperty("message").GetString().Should().Contain(words);
    }

    private static HttpClient Bearer(this WebApplicationFactory<Program> app, string token)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }
}
