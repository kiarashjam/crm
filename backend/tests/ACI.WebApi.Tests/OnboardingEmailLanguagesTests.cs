using System.Net;
using System.Text.Json;
using ACI.Application.Interfaces;
using ACI.Domain.Enums;
using ACI.Infrastructure.Migrations;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// The welcome email in each language: kept per language, and a handoff takes the one in its
/// own language. Never another language's: with none in its language but one in another, the
/// team is told and chooses; with none in any, the portal sends its own design.
/// </summary>
public class OnboardingEmailLanguagesTests
{
    private const string Portal = "https://portal.example.com/api/integrations/cadence/onboarding";

    private sealed class Receiver : IWebhookTransport
    {
        public readonly List<string> Bodies = new();

        public Task<WebhookPostResult> PostAsync(Uri url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct = default)
        {
            lock (Bodies) Bodies.Add(body);
            return Task.FromResult(new WebhookPostResult(200, null, null));
        }
    }

    private sealed class App : CustomWebApplicationFactory
    {
        public readonly Receiver Hook = new();
        public readonly MailServer Mail = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                services.AddScoped<IWebhookTransport>(_ => Hook);
                services.AddSingleton(Mail.Mock.Object);
            });
        }
    }

    private const string EnglishHtml = "<p>Hello {{firstName}}, starting {{startDate}}</p>";
    private static readonly object French = new { language = "fr", subject = "Bienvenue, {{firstName}}", html = "<p>Bonjour {{firstName}}, début : {{startDate}}</p>" };
    private static readonly object English = new { language = "en", subject = "Welcome, {{firstName}}", html = EnglishHtml };

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage res) =>
        JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();

    /// <summary>A workspace whose portal is set up, French by default, and its owner.</summary>
    private static async Task<(HttpClient Owner, Guid Org)> SetUpAsync(App app)
    {
        var (owner, ownerId) = await SignInAsync(app, "owner@example.ch");
        var org = await CreateAsync(app, ownerId, "Pavillon 46");
        owner.In(org);
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, defaultLanguage = "fr" })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.PostAsync("/api/onboarding/settings/secret", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        return (owner, org);
    }

    private static async Task<Guid> DealAsync(HttpClient owner, string name, string email)
    {
        var contact = await JsonAsync(await owner.PostAsync("/api/contacts", Body(new { name, email })));
        var deal = await JsonAsync(await owner.PostAsync("/api/deals", Body(new { name = $"Membership {name}", value = "4800", contactId = contact.GetProperty("id").GetGuid() })));
        return deal.GetProperty("id").GetGuid();
    }

    /// <summary>The email the portal was handed for the latest handoff: its subject and HTML, or nulls for the portal's own design.</summary>
    private static (string? Subject, string? Html) Handed(App app)
    {
        using var doc = JsonDocument.Parse(app.Hook.Bodies.Last());
        var email = doc.RootElement.GetProperty("payload").GetProperty("email");
        return email.ValueKind == JsonValueKind.Null
            ? (null, null)
            : (email.GetProperty("subject").GetString(), email.GetProperty("html").GetString());
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient client, string language) =>
        await JsonAsync(await client.PostAsync("/api/onboarding/preview", Body(new
        {
            name = "Jean Dupont", email = "jean@example.ch", startUndetermined = true, language,
        })));

    [Fact]
    public async Task EachLanguageKeepsItsOwnEmail_AndAHandoffTakesTheOneInItsLanguage()
    {
        await using var app = new App();
        var (owner, _) = await SetUpAsync(app);

        var saved = await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = new[] { English, French } }));
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        var settings = await JsonAsync(await owner.GetAsync("/api/onboarding/settings"));
        var emails = settings.GetProperty("emails").EnumerateArray().ToList();
        emails.Select(e => e.GetProperty("language").GetString()).Should().Equal(new[] { "fr", "en" }, "the default language comes first");
        emails[1].GetProperty("subject").GetString().Should().Be("Welcome, {{firstName}}");
        settings.GetProperty("emailSubject").GetString().Should().Be("Bienvenue, {{firstName}}", "the one email a client before languages knows is the default language's");

        (await owner.PostAsync($"/api/deals/{await DealAsync(owner, "Jean Dupont", "jean@example.ch")}/onboarding", Body(new { language = "en" })))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        (await owner.PostAsync($"/api/deals/{await DealAsync(owner, "Marie Curie", "marie@example.ch")}/onboarding", Body(new { language = "fr" })))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        await app.DispatchOutboxAsync();

        var english = app.Hook.Bodies.Single(b => b.Contains("jean@example.ch"));
        using (var doc = JsonDocument.Parse(english))
        {
            var payload = doc.RootElement.GetProperty("payload");
            payload.GetProperty("language").GetString().Should().Be("en");
            payload.GetProperty("email").GetProperty("subject").GetString().Should().Be("Welcome, Jean");
            payload.GetProperty("email").GetProperty("html").GetString().Should().Contain("Hello Jean, starting to be confirmed");
        }
        var french = app.Hook.Bodies.Single(b => b.Contains("marie@example.ch"));
        using (var doc = JsonDocument.Parse(french))
        {
            var payload = doc.RootElement.GetProperty("payload");
            payload.GetProperty("email").GetProperty("subject").GetString().Should().Be("Bienvenue, Marie");
            payload.GetProperty("email").GetProperty("html").GetString().Should().Contain("Bonjour Marie");
        }

        // The preview and the test show each language's own.
        (await PreviewAsync(owner, "en")).GetProperty("subject").GetString().Should().Be("Welcome, Jean");
        (await PreviewAsync(owner, "fr")).GetProperty("subject").GetString().Should().Be("Bienvenue, Jean");
        (await owner.PostAsync("/api/onboarding/test-email", Body(new
        {
            to = "sarah@pavillon46.ch", name = "Camille Laurent", email = "camille@example.com", startUndetermined = true, language = "en",
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        app.Mail.Sent.Should().ContainSingle().Which.Subject.Should().Be("[Test] Welcome, Camille");
    }

    [Fact]
    public async Task ALanguageWithNoEmailIsNeverSentAnotherLanguagesLetter_TheTeamIsToldAndChooses()
    {
        await using var app = new App();
        var (owner, _) = await SetUpAsync(app);
        // English left blank: it has none of its own.
        (await owner.PutAsync("/api/onboarding/settings", Body(new
        {
            webhookUrl = Portal, emails = new object[] { French, new { language = "en", subject = " ", html = "" } },
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await JsonAsync(await owner.GetAsync("/api/onboarding/settings"))).GetProperty("emails").GetArrayLength().Should().Be(1);

        // Someone who chose English is not sent the French letter: the preview and the handoff
        // both say there is no English email yet, and what to do.
        var preview = await owner.PostAsync("/api/onboarding/preview", Body(new
        {
            name = "Jean Dupont", email = "jean@example.ch", startUndetermined = true, language = "en",
        }));
        preview.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var refused = (await preview.Content.ReadAsStringAsync());
        refused.Should().Contain("Onboarding.NoWelcomeInLanguage")
            .And.Contain("There is no English welcome email yet")
            .And.Contain("send this welcome in French");
        var deal = await DealAsync(owner, "Jean Dupont", "jean@example.ch");
        (await owner.PostAsync($"/api/deals/{deal}/onboarding", Body(new { language = "en" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        app.Hook.Bodies.Should().BeEmpty("nothing was handed to the portal");

        // Sent in French, as the team chose, it goes with the French letter.
        (await owner.PostAsync($"/api/deals/{deal}/onboarding", Body(new { language = "fr" })))
            .StatusCode.Should().Be(HttpStatusCode.Created);
        await app.DispatchOutboxAsync();
        Handed(app).Subject.Should().Be("Bienvenue, Jean");

        // A handoff of its own email keeps it, whatever the workspace has.
        (await owner.PostAsync($"/api/deals/{await DealAsync(owner, "Anna Weber", "anna@example.ch")}/onboarding", Body(new
        {
            language = "en", emailSubject = "Just for Anna", emailHtml = "<p>Only this one, {{firstName}}</p>",
        }))).StatusCode.Should().Be(HttpStatusCode.Created);
        await app.DispatchOutboxAsync();
        Handed(app).Should().Be(("Just for Anna", "<p>Only this one, Anna</p>"));

        // English alone: a French handoff is refused the same way, the English one goes.
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = new[] { English } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await owner.PostAsync("/api/onboarding/preview", Body(new { name = "Jean Dupont", email = "jean@example.ch", startUndetermined = true, language = "fr" })))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PreviewAsync(owner, "en")).GetProperty("subject").GetString().Should().Be("Welcome, Jean");

        // With none written at all, the portal sends its own design, in any language.
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = Array.Empty<object>() })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await PreviewAsync(owner, "en")).GetProperty("usesReceiverDesign").GetBoolean().Should().BeTrue();
        (await PreviewAsync(owner, "fr")).GetProperty("usesReceiverDesign").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AnEmailGivenAsItStandsTakesNothingFromTheSavedOne_AsTheSettingsPageShowsItBeforeSaving()
    {
        await using var app = new App();
        var (owner, _) = await SetUpAsync(app);
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = new[] { French, English } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        Task<HttpResponseMessage> AskAsync(string? emailSubject, string? emailHtml, bool emailAsGiven, string language = "fr") =>
            owner.PostAsync("/api/onboarding/preview", Body(new
            {
                name = "Jean Dupont", email = "jean@example.ch", startUndetermined = true, language, emailSubject, emailHtml, emailAsGiven,
            }));
        async Task<JsonElement> ShownAsync(string? emailSubject, string? emailHtml, bool emailAsGiven) =>
            await JsonAsync(await AskAsync(emailSubject, emailHtml, emailAsGiven));

        // "Portal design" chosen and not saved: the HTML is empty, so the portal's design, not the saved HTML.
        var portalDesign = await ShownAsync("Bienvenue, {{firstName}}", null, emailAsGiven: true);
        portalDesign.GetProperty("usesReceiverDesign").GetBoolean().Should().BeTrue();
        portalDesign.GetProperty("subject").GetString().Should().Be("Bienvenue, Jean");
        portalDesign.GetProperty("html").GetString().Should().NotContain("Bonjour Jean", "the saved HTML is not the email being edited");

        // The subject cleared and not saved: the default subject, not the saved one.
        var noSubject = await ShownAsync(" ", "<p>Salut {{firstName}}</p>", emailAsGiven: true);
        noSubject.GetProperty("subject").GetString().Should().Be("Bienvenue chez Pavillon 46, Jean");
        noSubject.GetProperty("html").GetString().Should().Contain("Salut Jean").And.NotContain("Bonjour Jean");

        // Both cleared: nothing of the saved email is left.
        var cleared = await ShownAsync(null, null, emailAsGiven: true);
        cleared.GetProperty("usesReceiverDesign").GetBoolean().Should().BeTrue();
        cleared.GetProperty("subject").GetString().Should().Be("Bienvenue chez Pavillon 46, Jean");

        // The test email is the one shown.
        (await owner.PostAsync("/api/onboarding/test-email", Body(new
        {
            to = "sarah@pavillon46.ch", name = "Camille Laurent", email = "camille@example.com", startUndetermined = true, language = "fr",
            emailHtml = "<p>Salut {{firstName}}</p>", emailAsGiven = true,
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        var test = app.Mail.Sent.Should().ContainSingle().Subject;
        test.Subject.Should().Be("[Test] Bienvenue chez Pavillon 46, Camille");
        test.HtmlBody.Should().Contain("Salut Camille").And.NotContain("Bonjour Camille");

        // Not said to be as it stands (converting a lead, where an empty box means "the template"):
        // what is left empty is still the saved email's.
        var converting = await ShownAsync("Juste pour {{firstName}}", null, emailAsGiven: false);
        converting.GetProperty("subject").GetString().Should().Be("Juste pour Jean");
        converting.GetProperty("html").GetString().Should().Contain("Bonjour Jean");
        (await ShownAsync(null, "<p>Salut {{firstName}}</p>", emailAsGiven: false)).GetProperty("subject").GetString().Should().Be("Bienvenue, Jean");

        // Whether a language has an email still goes by what is saved: with one in French only,
        // an English email with no HTML is refused either way, and one with HTML is shown.
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = new[] { French } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var refused = await AskAsync("Welcome, {{firstName}}", null, emailAsGiven: true, language: "en");
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Onboarding.NoWelcomeInLanguage");
        (await JsonAsync(await AskAsync(null, EnglishHtml, emailAsGiven: true, language: "en")))
            .GetProperty("subject").GetString().Should().Be("Welcome to Pavillon 46, Jean");
    }

    [Fact]
    public async Task AClientThatKnowsOneEmailChangesTheDefaultLanguagesOnly_AndTheOldColumnsFollowIt()
    {
        await using var app = new App();
        var (owner, org) = await SetUpAsync(app);
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = new[] { French, English } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // As the page before languages saves: the one email, with no list of them.
        (await owner.PutAsync("/api/onboarding/settings", Body(new
        {
            webhookUrl = Portal, emailSubject = "Bienvenue au club", emailHtml = "<p>Nouveau</p>",
        }))).StatusCode.Should().Be(HttpStatusCode.OK);
        var emails = (await JsonAsync(await owner.GetAsync("/api/onboarding/settings"))).GetProperty("emails").EnumerateArray()
            .ToDictionary(e => e.GetProperty("language").GetString()!, e => e.GetProperty("html").GetString());
        emails.Should().BeEquivalentTo(new Dictionary<string, string?> { ["fr"] = "<p>Nouveau</p>", ["en"] = EnglishHtml }, "English is left as it was");

        // The release before reads the two old columns: they hold the default language's email.
        var stored = await app.Services.Read(db => db.OnboardingSettings.IgnoreQueryFilters().Single(s => s.OrganizationId == org));
        stored.EmailSubject.Should().Be("Bienvenue au club");
        stored.EmailHtml.Should().Be("<p>Nouveau</p>");
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, defaultLanguage = "en", emails = new[] { French, English } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        stored = await app.Services.Read(db => db.OnboardingSettings.IgnoreQueryFilters().Single(s => s.OrganizationId == org));
        stored.EmailSubject.Should().Be("Welcome, {{firstName}}");
    }

    [Fact]
    public async Task EachLanguagesEmailIsChecked_AndALanguageIsWrittenOnce()
    {
        await using var app = new App();
        var (owner, _) = await SetUpAsync(app);

        async Task<string> RefusedAsync(object emails)
        {
            var res = await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails }));
            res.StatusCode.Should().Be(HttpStatusCode.BadRequest);
            return await res.Content.ReadAsStringAsync();
        }
        (await RefusedAsync(new[] { new { language = "de", subject = "Willkommen", html = "" } })).Should().Contain("Each welcome email");
        (await RefusedAsync(new[] { French, French })).Should().Contain("one welcome email in French");
        (await RefusedAsync(new[] { French, new { language = "en", subject = "Hi", html = "<p>{{favouriteColour}}</p>" } }))
            .Should().Contain("English welcome email").And.Contain("{{favouriteColour}}");
        (await RefusedAsync(new[] { new { language = "en", subject = new string('x', 301), html = "" } })).Should().Contain("300");
        (await JsonAsync(await owner.GetAsync("/api/onboarding/settings"))).GetProperty("emails").GetArrayLength().Should().Be(0, "nothing refused was kept");
    }

    [Fact]
    public async Task EveryoneCanReadEachLanguagesEmail_ButOnlySomeoneWhoManagesSettingsChangesIt()
    {
        await using var app = new App();
        var (owner, org) = await SetUpAsync(app);
        (await owner.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = new[] { French, English } })))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        foreach (var (email, role) in new[] { ("viewer@example.ch", OrgMemberRole.Viewer), ("seller@example.ch", OrgMemberRole.Member) })
        {
            var (client, userId) = await SignInAsync(app, email);
            await AddMemberAsync(app, org, userId, role);
            client.In(org);
            var read = await JsonAsync(await client.GetAsync("/api/onboarding/settings"));
            read.GetProperty("emails").GetArrayLength().Should().Be(2, $"a {role} sees the email in each language");
            (await PreviewAsync(client, "en")).GetProperty("subject").GetString().Should().Be("Welcome, Jean", $"a {role} sees each language's preview");
            (await client.PutAsync("/api/onboarding/settings", Body(new { webhookUrl = Portal, emails = new[] { French } })))
                .StatusCode.Should().Be(HttpStatusCode.Forbidden, $"a {role} may not change it");
        }
        var (viewer, viewerId) = await SignInAsync(app, "vera@example.ch");
        await AddMemberAsync(app, org, viewerId, OrgMemberRole.Viewer);
        viewer.In(org);
        (await viewer.PostAsync("/api/onboarding/test-email", Body(new { name = "Camille Laurent", email = "camille@example.com", startUndetermined = true, language = "en" })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "a test email is sent, and a viewer sends nothing");
        app.Mail.Sent.Should().BeEmpty();
        (await JsonAsync(await owner.GetAsync("/api/onboarding/settings"))).GetProperty("emails").GetArrayLength().Should().Be(2);
    }

    [Fact]
    public void TheMigrationCopiesTheEmailIntoItsTable_AndLeavesTheOldColumnsForTheReleaseBefore()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer("Server=not-connected;Database=none;Trusted_Connection=True;")
            .Options;
        using var db = new AppDbContext(options);
        var ids = db.GetService<IMigrationsAssembly>().Migrations.Keys.ToList();
        var ours = ids.Single(id => id.EndsWith("_AddWelcomeEmailLanguages", StringComparison.Ordinal));
        var script = db.GetService<IMigrator>().GenerateScript(ids[ids.IndexOf(ours) - 1], ours);

        var created = script.IndexOf("CREATE TABLE [OnboardingEmailVersions]", StringComparison.Ordinal);
        var copied = script.IndexOf("INSERT INTO [OnboardingEmailVersions]", StringComparison.Ordinal);
        created.Should().BeGreaterThan(-1);
        copied.Should().BeGreaterThan(created, "the email is copied once its table is there");
        script.Should().NotContain("DROP COLUMN", "the release before reads EmailSubject and EmailHtml still");
        AddWelcomeEmailLanguages.CopyTheWelcomeEmailSql.Should().Contain("[DefaultLanguage]", "the one email becomes the default language's");
    }

    [SqlServerFact]
    public async Task TheMigrationMakesEachWorkspacesOneEmailItsDefaultLanguages_AndASecondRunAddsNothing()
    {
        await SqlServerApp.WaitForServerAsync();
        var database = await SqlServerApp.NewDatabaseAsync();
        try
        {
            var migrations = SqlServerSchema.AllMigrationIds();
            var ours = migrations.Single(m => m.EndsWith("_AddWelcomeEmailLanguages", StringComparison.Ordinal));
            await using (var db = SqlServerSchema.Context(database))
                await db.GetService<IMigrator>().MigrateAsync(migrations[migrations.ToList().IndexOf(ours) - 1]);

            async Task<Guid> Workspace(string language, string? subject, string? html)
            {
                var id = Guid.NewGuid();
                static string Text(string? s) => s == null ? "NULL" : $"N'{s.Replace("'", "''")}'";
                await SqlServerApp.ExecuteAsync(database, $@"
                    INSERT INTO [OnboardingSettings] ([Id], [OrganizationId], [Enabled], [EmailSubject], [EmailHtml], [DefaultLanguage],
                        [AddToClubMembers], [UpdatedAtUtc])
                    VALUES ('{id}', '{Guid.NewGuid()}', 1, {Text(subject)}, {Text(html)}, N'{language}', 1, SYSUTCDATETIME());");
                return id;
            }
            var english = await Workspace("en", "Welcome, {{firstName}}", "<p>Hello</p>");
            var subjectOnly = await Workspace("fr", "Bienvenue", null);
            var none = await Workspace("fr", null, null);

            await SqlServerSchema.MigrateAloneAsync(database);

            async Task<object?> Of(Guid settings, string column) =>
                await SqlServerApp.ScalarAsync(database, $"SELECT [{column}] FROM [OnboardingEmailVersions] WHERE [OnboardingSettingsId] = '{settings}'");
            (await Of(english, "Language")).Should().Be("en");
            (await Of(english, "Subject")).Should().Be("Welcome, {{firstName}}");
            (await Of(english, "Html")).Should().Be("<p>Hello</p>");
            (await Of(subjectOnly, "Language")).Should().Be("fr");
            (await Of(subjectOnly, "Html")).Should().BeNull("a subject alone carries no HTML (ScalarAsync reads NULL as null)");
            (await Of(none, "Language")).Should().BeNull("nothing was written, so the portal's design goes on");
            (await SqlServerApp.ScalarAsync(database, $"SELECT [EmailHtml] FROM [OnboardingSettings] WHERE [Id] = '{english}'"))
                .Should().Be("<p>Hello</p>", "the old columns stay for the release before");

            await SqlServerApp.ExecuteAsync(database, AddWelcomeEmailLanguages.CopyTheWelcomeEmailSql);
            (await SqlServerApp.ScalarAsync(database, "SELECT COUNT(*) FROM [OnboardingEmailVersions]")).Should().Be(2);
        }
        finally
        {
            await SqlServerApp.DropDatabaseAsync(database);
        }
    }
}
