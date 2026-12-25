using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.FindWorld;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>Whom of a list from somewhere else the workspace knows: the surest first, each person in their place, and nothing told that is closed to Claude.</summary>
public class AssistantKnownTests
{
    private static object Somebody(string? name = null, string? email = null, string? phone = null) => new { name, emails = email == null ? null : new[] { email }, phones = phone == null ? null : new[] { phone } };

    /// <summary>For each of them who they are: "lead Käthi Keller by email".</summary>
    private static async Task<List<string>> KnownAsync(HttpClient client, object[] people, params string[] kinds) =>
        (await AskAsync(client, "known", new { people, kinds = kinds.Length == 0 ? null : kinds })).GetProperty("known").EnumerateArray()
            .Select(one => string.Join(", ", one.EnumerateArray().Select(k => $"{k.GetProperty("kind")} {k.GetProperty("title")} by {k.GetProperty("by")}"))).ToList();

    private static Task<FindWorld> WorldAsync() => OpenAsync((w, db) =>
    {
        Lead Of(string name, string email, string? phone = null, string? person = null, Guid? contact = null) => new()
        {
            Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = name, Email = email, Phone = phone, ContactPersonName = person, ConvertedToContactId = contact, IsConverted = contact != null, Status = "New", CreatedAtUtc = Now,
        };
        var customer = new Contact { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = "Olga Blanc", Email = "olga@example.com", CreatedAtUtc = Now };
        db.Contacts.Add(customer);
        var asked = db.Contacts.Single(c => c.Id == w.Ids["contact"]);
        (asked.Phone, asked.DoNotContact) = ("+41 79 555 70 80", true);
        db.Leads.AddRange(Of("Zoé Martin", "zoe@example.com", "+41 79 555 10 20"), Of("Hotel Aare", "desk@example.com", person: "Urs Aebi"), Of("Olga Old", "old@example.com", contact: customer.Id));
        foreach (var name in new[] { "Hôtel du Lac SA", "Weinbau Müller S.à r.l.", "SA" }) db.Companies.Add(new Company { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = name, Location = "Vevey", CreatedAtUtc = Now });
        db.ClubMembers.AddRange(
            new ClubMember { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, FirstName = "Marc", LastName = "Rey", Email = Secret + ".marc@example.com", Phone = "079 555 30 40", Tier = "Gold", Status = "Active", Notes = Secret },
            new ClubMember { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, FirstName = "Gone", LastName = "Member", Email = "gone@example.com", ErasedAtUtc = Now });
        for (var i = 0; i < 7; i++) db.Leads.Add(Of("Anna Muster", $"muster{i}@example.com"));
    });

    [Fact]
    public async Task EverybodyIsKnownByTheirAddressOrNumber_AndOtherwiseOnlyByName()
    {
        await using var world = await WorldAsync();

        var known = await KnownAsync(world.Anna.Client,
        [
            Somebody("Somebody else", " ZOE@Example.com "), Somebody("Zoé M.", phone: "0041 79 555 10 20"), Somebody("MARTIN, Zoe"), Somebody("Urs Aebi"), Somebody("Marc", "nobody@example.com", "+41795553040"),
            Somebody(email: Secret + ".marc@example.com"), Somebody("Hôtel du Lac", "zoe@example.com"), Somebody("Nobody Atall", "nobody@example.com", "12"), Somebody("Gone Member", "gone@example.com"), Somebody(),
        ]);

        known.Should().Equal(
            "lead Zoé Martin by email", "lead Zoé Martin by phone", "lead Zoé Martin by name", "lead Hotel Aare by name", "member Marc Rey by phone",
            "member Marc Rey by email", "lead Zoé Martin by email, company Hôtel du Lac SA by name", "", "", "");
        (await KnownAsync(world.Anna.Client, [Somebody("Anna Muster", "muster3@example.com")]))[0].Split(", ").Should().HaveCount(7).And.StartWith("lead Anna Muster by email");
    }

    [Fact]
    public async Task ALeadAndTheContactThatTheAppKeepsForItAreOnePerson()
    {
        await using var world = await WorldAsync();
        object[] people = [Somebody("Käthi Keller", "kaethi@example.com"), Somebody(phone: "079 555 70 80"), Somebody(email: "olga@example.com"), Somebody(email: "old@example.com"), Somebody("Olga Old")];

        (await KnownAsync(world.Anna.Client, people)).Should().Equal(
            "lead Käthi Keller by email", "lead Käthi Keller by phone", "contact Olga Blanc by email", "contact Olga Blanc by email", "contact Olga Blanc by name");
        (await KnownAsync(world.Anna.Client, people, "contact")).Should().Equal("contact Käthi Keller by email", "contact Käthi Keller by phone", "contact Olga Blanc by email", "", "");
        (await KnownAsync(world.Anna.Client, people, "lead")).Should().Equal("lead Käthi Keller by email", "lead Käthi Keller by phone", "lead Olga Old by email", "lead Olga Old by email", "lead Olga Old by name");
        (await AskAsync(world.Anna.Client, "known", new { people = new[] { people[0] } })).GetProperty("known")[0][0].GetProperty("state").GetString().Should().Be("Connected, do not contact");
    }

    [Fact]
    public async Task ACompanyIsKnownWithoutItsLegalForm()
    {
        await using var world = await WorldAsync();

        (await KnownAsync(world.Anna.Client, [Somebody("hotel du lac"), Somebody("Hôtel du Lac AG"), Somebody("Müller Weinbau Sàrl"), Somebody("SA"), Somebody("Lac SA")], "company"))
            .Should().Equal("company Hôtel du Lac SA by name", "company Hôtel du Lac SA by name", "company Weinbau Müller S.à r.l. by name", "company SA by name", "");
    }

    [Fact]
    public async Task ANameIsTheSameHoweverItIsSpelled()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = "Anaïs Müller", Email = "anais@example.com", Status = "New", CreatedAtUtc = Now });
            db.Companies.Add(new Company { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = "Hôtel Riviera AG Zürich", CreatedAtUtc = Now });
        });

        (await KnownAsync(world.Anna.Client, [Somebody("Anais Mueller"), Somebody("MULLER Anaïs"), Somebody("Hotel Riviera AG Zuerich"), Somebody("Hotel Riviera Zurich")])).Should().Equal(
            "lead Anaïs Müller by name", "lead Anaïs Müller by name", "company Hôtel Riviera AG Zürich by name", "company Hôtel Riviera AG Zürich by name");
    }

    [Fact]
    public async Task ACompanyIsKnownWithoutItsFamilyAndItsTown_AndSaysWhetherItIsAClient()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            Guid Of(string name, string? town, string? industry = null)
            {
                var company = new Company { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = name, Location = town, Industry = industry, CreatedAtUtc = Now };
                db.Companies.Add(company);
                return company.Id;
            }
            void Deal(Guid company, decimal amount, bool? won, Guid owner, bool isPrivate = false) => db.Deals.Add(new Deal
            {
                Id = Guid.NewGuid(), UserId = owner, OrganizationId = w.Club, Name = "Wine for us", Value = "", Amount = amount, Currency = "CHF", CompanyId = company, IsWon = won, IsPrivate = isPrivate, CreatedAtUtc = Now,
            });
            var lion = Of("Weinhandlung Zum Löwen SA", "Bern", "Watches");
            var sons = Of("Weinhandlung Zum Löwen & Söhne", "Vevey");
            Of("Weinhandlung Zum Löwen SA Genève", "Genève");
            Of("Weinhandlung Zur Krone AG", "Bern");
            Of("Bern Genève", "Bern");
            Deal(lion, 11100, null, w.Anna.Id);
            Deal(sons, 500, true, w.Anna.Id);
            Deal(sons, 400, true, w.Anna.Id);
            Deal(sons, 77000, null, w.Ben.Id, isPrivate: true);
        });
        async Task<List<string>> CompaniesAsync(HttpClient client, string name) => (await AskAsync(client, "known", new { people = new[] { Somebody(name) }, kinds = new[] { "company" } })).GetProperty("known")[0]
            .EnumerateArray().Select(k => $"{k.GetProperty("title")}: {k.GetProperty("detail")}").ToList();

        (await CompaniesAsync(world.Anna.Client, "Weinhandlung zum Löwen & Söhne")).Should().Equal(
            "Weinhandlung Zum Löwen & Söhne: Vevey, no open deal, 2 won (CHF 900)", "Weinhandlung Zum Löwen SA: Bern, Watches, 1 open deal (CHF 11,100), none won", "Weinhandlung Zum Löwen SA Genève: Genève, no open deal, none won");
        (await CompaniesAsync(world.Ben.Client, "Weinhandlung zum Löwen")).Should().HaveCount(3).And.Contain(c => c.StartsWith("Weinhandlung Zum Löwen & Söhne: Vevey, 1 open deal ("));
        (await CompaniesAsync(world.Anna.Client, "Bern")).Should().BeEmpty("a town alone is no name");
        await world.SwitchOffAsync("sales");
        (await CompaniesAsync(world.Anna.Client, "Weinhandlung Zur Krone")).Should().Equal("Weinhandlung Zur Krone AG: Bern");
    }

    [Fact]
    public async Task OnlyWhatIsThereForThemIsLookedThrough()
    {
        await using var world = await WorldAsync();
        async Task<string> LookedAsync(params string[] kinds) =>
            string.Join(" ", (await AskAsync(world.Vera.Client, "known", new { people = new[] { Somebody("Zoé Martin") }, kinds })).GetProperty("looked").EnumerateArray().Select(k => k.GetString()));
        (await LookedAsync()).Should().Be("member contact lead company");
        (await LookedAsync("company", "lead")).Should().Be("lead company");

        await world.App.ChangeAsync(db => (db.Organizations.Single(o => o.Id == world.Club).SalesModuleOff, db.Organizations.Single(o => o.Id == world.Club).ClubModuleOff) = (true, true));

        (await LookedAsync()).Should().Be("contact company");
        (await LookedAsync("lead")).Should().BeEmpty();
        (await KnownAsync(world.Anna.Client, [Somebody("Zoé Martin", "zoe@example.com"), Somebody("Marc Rey")])).Should().Equal("", "");
    }

    [Theory]
    [InlineData("""{ }""", "invalid")]
    [InlineData("""{ "people": [] }""", "invalid")]
    [InlineData("""{ "people": [null] }""", "invalid")]
    [InlineData("""{ "people": [{ "name": "Anna" }], "kinds": ["deal"] }""", "unknown_choice")]
    public async Task WhatItCannotAnswerIsRefused(string question, string errorType)
    {
        await using var world = await OpenAsync();
        Task<HttpResponseMessage> AskedAsync(string body) => world.Anna.Client.PostAsync("/api/assistant/look/known", new StringContent(body, System.Text.Encoding.UTF8, "application/json"));

        await (await AskedAsync(question)).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, errorType);
        await (await AskedAsync(JsonSerializer.Serialize(new { people = Enumerable.Repeat(new { name = "Anna" }, 501) }))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
    }
}
