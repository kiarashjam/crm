using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.ClubTeam;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>The companies as a list: which firms of a town or a trade there are, whom to ask for, and what they bought.</summary>
public class AssistantCompaniesTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static string Day(int days) => $"{TimeZoneInfo.ConvertTimeFromUtc(Now.AddDays(days), TimeZoneInfo.FindSystemTimeZoneById("Europe/Zurich")):yyyy-MM-dd}";

    private static Task SeedAsync(ClubTeam team) => team.App.ChangeAsync(db =>
    {
        var cellar = Company("Cave du Lac SA", "Neuchâtel", "Wine");
        var garage = Company("Garage Perret", "Neuchâtel", "Cars");
        Company("Weinhandlung Zur Krone", "Bern", " wine ");
        Company("No more than a name", null, null);
        // Whom the team last had to do with is the one to ask for.
        var (anna, urs) = (Contact("Anna Aebi", cellar), Contact("Urs Meier", cellar, c => { c.JobTitle = "Buyer"; c.Phone = "+41 44 555 01 01"; c.DoNotContact = true; }));
        Contact("Gone Longago", garage, c => c.IsArchived = true);
        Talk("call", 40, anna);
        Talk("meeting", 4, urs);
        Deal("Tasting", 1000.50m, null, d => d.CompanyId = cellar);
        Deal("Through its contact", 500, null, d => d.ContactId = anna);
        Deal("Last year", 3000, true, d => (d.CompanyId, d.Currency) = (cellar, "EUR"));
        Deal("Said no", 9000, false, d => d.CompanyId = garage);
        Deal("The owner's own", 77000, null, d => (d.CompanyId, d.IsPrivate) = (garage, true));

        Guid Company(string name, string? town, string? industry)
        {
            var company = new Company { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Location = town, Industry = industry, CreatedAtUtc = Now };
            db.Companies.Add(company);
            return company.Id;
        }
        Guid Contact(string name, Guid company, Action<Contact>? more = null)
        {
            var contact = new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Email = $"{Guid.NewGuid():N}@example.com", CompanyId = company, CreatedAtUtc = Now };
            more?.Invoke(contact);
            db.Contacts.Add(contact);
            return contact.Id;
        }
        void Talk(string type, int daysAgo, Guid contact) =>
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Type = type, ContactId = contact, OccurredAtUtc = Now.AddDays(-daysAgo), CreatedAtUtc = Now });
        void Deal(string name, decimal amount, bool? won, Action<Deal> more)
        {
            var deal = new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Value = "", Amount = amount, Currency = "CHF", IsWon = won, CreatedAtUtc = Now };
            more(deal);
            db.Deals.Add(deal);
        }
    });

    private static IEnumerable<string> Names(JsonElement answer) => answer.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("name").GetString()!);

    private static string Sum(JsonElement deals) => deals.ValueKind == JsonValueKind.Null ? "none"
        : $"{deals.GetProperty("count")}: {string.Join(" + ", deals.GetProperty("sum").EnumerateObject().Select(s => $"{s.Name} {s.Value.GetDecimal():0.##}"))}";

    /// <summary>On both hosts.</summary>
    private static async Task ListedAsync(ClubTeam team)
    {
        await SeedAsync(team);

        var all = await LookAsync(team.Rep, "companies", new { });
        Names(all).Should().Equal("Cave du Lac SA", "Garage Perret", "No more than a name", "Weinhandlung Zur Krone");
        var cellar = all.GetProperty("items")[0];
        var contact = cellar.GetProperty("contact");
        (contact.GetProperty("name").GetString(), contact.GetProperty("jobTitle").GetString(), contact.GetProperty("phone").GetString(), contact.GetProperty("doNotContact").GetBoolean()).Should().Be(("Urs Meier", "Buyer", "+41 44 555 01 01", true));
        (cellar.GetProperty("town").GetString(), cellar.GetProperty("industry").GetString(), cellar.GetProperty("people").GetInt32()).Should().Be(("Neuchâtel", "Wine", 2));
        (Sum(cellar.GetProperty("open")), Sum(cellar.GetProperty("won")), cellar.GetProperty("lastContact").GetString()).Should().Be(("2: CHF 1500.5", "1: EUR 3000", $"{Day(-4)}, meeting, René Rep"));
        var garage = all.GetProperty("items")[1];
        (garage.GetProperty("contact").ValueKind, garage.GetProperty("people").GetInt32(), Sum(garage.GetProperty("open"))).Should().Be((JsonValueKind.Null, 0, "none"), "nobody is told of somebody else's private deal");
        Sum((await LookAsync(team.Owner, "companies", new { words = "perret" })).GetProperty("items")[0].GetProperty("open")).Should().Be("1: CHF 77000");

        Names(await LookAsync(team.Rep, "companies", new { industry = "wine" })).Should().Equal("Cave du Lac SA", "Weinhandlung Zur Krone");
        Names(await LookAsync(team.Rep, "companies", new { town = "Neuchatel" })).Should().Equal("Cave du Lac SA", "Garage Perret");
        Names(await LookAsync(team.Rep, "companies", new { words = new[] { "Weinhandlung", "cave" } })).Should().Equal("Cave du Lac SA", "Weinhandlung Zur Krone");
        Names(await LookAsync(team.Rep, "companies", new { deals = "open" })).Should().Equal("Cave du Lac SA");
        Names(await LookAsync(team.Rep, "companies", new { deals = "none" })).Should().Equal("Garage Perret", "No more than a name", "Weinhandlung Zur Krone");
        Names(await LookAsync(team.Rep, "companies", new { take = 2, page = 2 })).Should().Equal("No more than a name", "Weinhandlung Zur Krone");

        var towns = await LookAsync(team.Rep, "companies", new { groupBy = "town" });
        towns.GetProperty("items").ValueKind.Should().Be(JsonValueKind.Null);
        towns.GetProperty("groups").EnumerateArray().Select(g => $"{g.GetProperty("key")} {g.GetProperty("count")}").Should().Equal("Neuchâtel 2", "Bern 1", "No town 1");
    }

    [Fact]
    public async Task TheCompaniesOfATownOrATrade_WithWhomToAskForAndTheirDeals()
    {
        await using var team = await OpenAsync();
        await ListedAsync(team);

        (await LookAsync(team.Rep, "companies", new { town = "Bern" })).GetProperty("allHave").ValueKind.Should().Be(JsonValueKind.Null, "one alone has nothing in common with others");
        (await LookAsync(team.Rep, "companies", new { town = "Neuchâtel" })).GetProperty("allHave").GetProperty("town").GetString().Should().Be("Neuchâtel");
        (await RefusedAsync(team.Rep, "companies", new { industry = "Fishing" })).Should().Contain("Wine").And.Contain("Cars");
        (await RefusedAsync(team.Rep, "companies", new { deals = "lost" })).Should().Contain("open, won, none");

        await team.App.ChangeAsync(db => db.Organizations.Single(o => o.Id == team.Org).SalesModuleOff = true);
        var without = (await LookAsync(team.Rep, "companies", new { })).GetProperty("items")[0];
        (without.GetProperty("name").GetString(), without.GetProperty("open").ValueKind).Should().Be(("Cave du Lac SA", JsonValueKind.Null), "without the sales the companies are there, and no deals");
        (await team.Rep.PostAsync("/api/assistant/look/companies", Body(new { deals = "won" }))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [SqlServerFact]
    public Task TheCompaniesOfATownOrATrade_OnSqlServer() => OnSqlServerAsync(ListedAsync);
}
