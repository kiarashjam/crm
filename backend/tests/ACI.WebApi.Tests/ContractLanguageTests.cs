using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// The club promised that contract emails reach the person signing in their language: the one set
/// on the contract's lead, else the one of the club member its deal or lead became, else the
/// workspace's welcome language, else French. Shown through the one reminder, which the job sends
/// with nobody signed in, reading each contract in its own workspace.
/// </summary>
public class ContractLanguageTests
{
    /// <summary>The app with a mail server that remembers who it reminded, and in which language.</summary>
    private sealed class App : CustomWebApplicationFactory
    {
        public readonly Dictionary<string, string> Reminded = new(StringComparer.OrdinalIgnoreCase);

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services =>
            {
                var sender = new Mock<IEmailSender>();
                sender.Setup(s => s.SendContractReminderEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
                        It.IsAny<DateTime?>(), It.IsAny<DateTime?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                    .Callback((string to, string _, string _, string _, DateTime? _, DateTime? _, string language, CancellationToken _) =>
                    {
                        lock (Reminded) Reminded[to] = language;
                    })
                    .ReturnsAsync(true);
                services.AddSingleton(sender.Object);
            });
        }
    }

    private static Task RemindAsync(App app) =>
        new ContractReminderBackgroundService(app.Services.GetRequiredService<IServiceScopeFactory>(), new JobHeartbeats(),
            NullLogger<ContractReminderBackgroundService>.Instance).RemindAsync(CancellationToken.None);

    private static async Task SaveAsync(App app, params object[] rows)
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AddRange(rows);
        await db.SaveChangesAsync();
    }

    /// <summary>A contract sent four days ago and never opened: due its reminder.</summary>
    private static Contract Unopened(Guid org, Guid owner, string to, Guid? lead = null, Guid? deal = null) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = org, LeadId = lead, DealId = deal, Status = ContractStatuses.Sent, Title = "Membership agreement",
        Body = "Agreement", CounterpartyName = "", CounterpartyEmail = to, CreatedByUserId = owner, SentByUserId = owner,
        CreatedAtUtc = DateTime.UtcNow.AddDays(-5), UpdatedAtUtc = DateTime.UtcNow.AddDays(-4), SentAtUtc = DateTime.UtcNow.AddDays(-4),
        SigningTokenExpiresAtUtc = DateTime.UtcNow.AddDays(26),
    };

    private static Lead NewLead(Guid org, Guid owner, string name, string? language, Guid? deal = null) => new()
    {
        Id = Guid.NewGuid(), UserId = owner, OrganizationId = org, Name = name, Email = $"{name.ToLowerInvariant()}@example.ch", Status = "New",
        Language = language, ConvertedToDealId = deal, CreatedAtUtc = DateTime.UtcNow,
    };

    private static Deal NewDeal(Guid org, Guid owner, Guid? contact = null) => new()
    {
        Id = Guid.NewGuid(), UserId = owner, OrganizationId = org, Name = "Founding membership", Amount = 2400, Value = "2400", Currency = "CHF",
        ContactId = contact, CreatedAtUtc = DateTime.UtcNow,
    };

    private static ClubMember NewMember(Guid org, Guid owner, string name, string? language, Guid? lead = null, Guid? deal = null, Guid? contact = null) => new()
    {
        Id = Guid.NewGuid(), OrganizationId = org, OwnerUserId = owner, FirstName = name, LastName = "Muster", Email = $"{name.ToLowerInvariant()}.member@example.ch",
        Status = "Active", JoinedAtUtc = DateTime.UtcNow, RenewsAtUtc = DateTime.UtcNow.AddYears(1),
        LeadId = lead, DealId = deal, ContactId = contact, PreferredLanguage = language,
    };

    [Fact]
    public async Task EachSignerIsRemindedInTheLanguageOfTheirLead_ElseOfTheMemberTheyBecame()
    {
        using var app = new App();
        var (_, owner) = await SignInAsync(app, "owner@pavillon46.ch");
        var org = await CreateAsync(app, owner, "Pavillon 46");

        // Anna's lead says German: the lead comes first, whatever her member record says.
        var anna = NewLead(org, owner, "Anna", "de");
        // Ben's lead says nothing; he became a member through the deal his lead turned into, in English.
        var bensDeal = NewDeal(org, owner);
        var ben = NewLead(org, owner, "Ben", null, bensDeal.Id);
        // Clara's contract was drafted on a deal alone; the deal's contact is a member who reads German.
        var clarasContact = Guid.NewGuid();
        var clarasDeal = NewDeal(org, owner, clarasContact);
        // David's lead says nothing either; the member who came in as that lead reads English.
        var david = NewLead(org, owner, "David", null);
        await SaveAsync(app, anna, bensDeal, ben, clarasDeal, david,
            NewMember(org, owner, "Anna", "en", lead: anna.Id),
            NewMember(org, owner, "Ben", "en", deal: bensDeal.Id),
            NewMember(org, owner, "Clara", "de", contact: clarasContact),
            NewMember(org, owner, "David", "en", lead: david.Id),
            Unopened(org, owner, "anna@example.ch", lead: anna.Id),
            Unopened(org, owner, "ben@example.ch", lead: ben.Id),
            Unopened(org, owner, "clara@example.ch", deal: clarasDeal.Id),
            Unopened(org, owner, "david@example.ch", lead: david.Id),
            // Nobody known: the workspace has no welcome language saved, so French.
            Unopened(org, owner, "emile@example.ch"));

        await RemindAsync(app);

        app.Reminded.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["anna@example.ch"] = "de",
            ["ben@example.ch"] = "en",
            ["clara@example.ch"] = "de",
            ["david@example.ch"] = "en",
            ["emile@example.ch"] = "fr",
        });
        (await app.Services.Read(db => db.Contracts.Count(c => c.ReminderSentAtUtc != null))).Should().Be(5, "each is reminded once");
    }

    [Fact]
    public async Task ASignerNobodyKnowsTheLanguageOf_IsRemindedInTheirWorkspacesWelcomeLanguage()
    {
        using var app = new App();
        var (_, owner) = await SignInAsync(app, "owner@pavillon46.ch");
        var english = await CreateAsync(app, owner, "Lake Club");
        var french = await CreateAsync(app, owner, "Pavillon 46");
        var lead = NewLead(english, owner, "Fiona", null);
        // The welcome starts in English in one workspace; the other never saved its settings.
        await SaveAsync(app, lead,
            new OnboardingSettings { Id = Guid.NewGuid(), OrganizationId = english, DefaultLanguage = "en", UpdatedAtUtc = DateTime.UtcNow },
            Unopened(english, owner, "fiona@example.ch", lead: lead.Id),
            Unopened(english, owner, "guest@example.ch"),
            Unopened(french, owner, "invite@example.ch"));

        await RemindAsync(app);

        app.Reminded.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["fiona@example.ch"] = "en",
            ["guest@example.ch"] = "en",
            ["invite@example.ch"] = "fr",
        }, "each contract is read in its own workspace, with that workspace's welcome language");
    }
}
