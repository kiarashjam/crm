using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ACI.Application.Common.I18n;
using ACI.Application.Interfaces;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// The language Cadence writes to a lead in: set on the lead (French, English or German), given
/// by the website they signed up or booked on, carried onto the member they become and into
/// their welcome, and read by the meeting invitation to send each letter to its readers only.
/// A lead with none follows the workspace's: the language its welcome starts in, else French.
/// </summary>
public class LeadLanguageTests
{
    private const string Portal = "https://portal.example.com/api/integrations/cadence/onboarding";
    private const string Key = "pavillon-website-key";

    private sealed class Receiver : IWebhookTransport
    {
        public readonly List<string> Bodies = new();

        public Task<WebhookPostResult> PostAsync(Uri url, string body, IReadOnlyDictionary<string, string> headers, CancellationToken ct = default)
        {
            lock (Bodies) Bodies.Add(body);
            return Task.FromResult(new WebhookPostResult(200, null, """{"accountId":"m1","status":"created"}"""));
        }
    }

    private sealed class App : CustomWebApplicationFactory
    {
        public readonly Receiver Hook = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.ConfigureTestServices(services => services.AddScoped<IWebhookTransport>(_ => Hook));
        }
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res, string step, HttpStatusCode? expected = null)
    {
        var body = await res.Content.ReadAsStringAsync();
        if (expected is { } code) res.StatusCode.Should().Be(code, $"{step}: {body}");
        else res.IsSuccessStatusCode.Should().BeTrue($"{step} should succeed, got {(int)res.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string? Language(JsonElement lead) =>
        lead.TryGetProperty("language", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private sealed record Club(App App, HttpClient Owner, HttpClient Website, Guid OwnerId, Guid Org, string Secret);

    /// <summary>Pavillon 46: its website's key for sending leads, its portal and booking page, its welcome in French.</summary>
    private static async Task<Club> ClubAsync(App app)
    {
        var (owner, ownerId) = await SignInAsync(app, "owner@pavillon46.ch");
        var org = await CreateAsync(app, ownerId, "Pavillon 46");
        owner.In(org);
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.Organizations.FindAsync(org);
            row!.WebhookApiKeyHash = ACI.Application.Services.OrganizationService.HashApiKey(Key);
            await db.SaveChangesAsync();
        }
        await Json(await owner.PutAsync("/api/onboarding/settings", Body(new
        {
            webhookUrl = Portal, defaultLanguage = "fr", bookingPageUrl = "https://pavillon46.ch/rendez-vous",
        })), "settings");
        var secret = (await Json(await owner.PostAsync("/api/onboarding/settings/secret", null), "secret")).GetProperty("secret").GetString()!;
        var website = app.CreateClient();
        website.DefaultRequestHeaders.Add("X-Api-Key", Key);
        return new Club(app, owner, website, ownerId, org, secret);
    }

    private static async Task<Guid> LeadAsync(Club club, string name, string email, string? language = null) =>
        (await Json(await club.Owner.PostAsync("/api/leads", Body(new { name, email, status = "New", language })), $"lead {name}"))
            .GetProperty("id").GetGuid();

    private static async Task<JsonElement> ReadAsync(Club club, Guid lead) => await Json(await club.Owner.GetAsync($"/api/leads/{lead}"), "read the lead");

    [Fact]
    public void ALeadWithNoLanguage_FollowsTheWorkspacesWelcome_ElseFrench()
    {
        AppLanguages.ForLead("en", "fr").Should().Be("en");
        AppLanguages.ForLead("de-CH", "fr").Should().Be("de", "a locale name is read as its language");
        AppLanguages.ForLead(null, "en").Should().Be("en");
        AppLanguages.ForLead("", null).Should().Be("fr");
        AppLanguages.ForLead("it", "it").Should().Be("fr", "a language Cadence does not write in is passed over");
    }

    [Fact]
    public async Task ALeadsLanguage_IsSetChangedAndCleared_AndOnlyCadencesLanguagesAreTaken()
    {
        await using var app = new App();
        var club = await ClubAsync(app);

        var lea = await LeadAsync(club, "Léa Favre", "lea@example.ch", "fr-CH");
        Language(await ReadAsync(club, lea)).Should().Be("fr", "a locale name is kept as its language");
        Language(await Json(await club.Owner.PutAsync($"/api/leads/{lea}", Body(new { language = "en" })), "switch her to English"))
            .Should().Be("en");
        Language(await Json(await club.Owner.PutAsync($"/api/leads/{lea}", Body(new { phone = "+41 79 123 45 67" })), "change her phone"))
            .Should().Be("en", "an edit that leaves the language out keeps it");
        Language(await Json(await club.Owner.PutAsync($"/api/leads/{lea}", Body(new { language = (string?)null })), "clear it"))
            .Should().BeNull("null takes it off: she follows the workspace's language again");
        await Json(await club.Owner.PutAsync($"/api/leads/{lea}", Body(new { language = "de" })), "German");
        Language(await Json(await club.Owner.PutAsync($"/api/leads/{lea}", Body(new { language = "" })), "empty"))
            .Should().BeNull("empty is no choice, as null is");

        var refused = await club.Owner.PutAsync($"/api/leads/{lea}", Body(new { language = "it" }));
        refused.StatusCode.Should().Be(HttpStatusCode.BadRequest, await refused.Content.ReadAsStringAsync());
        var refusedNew = await club.Owner.PostAsync("/api/leads", Body(new { name = "Gianni Rossi", email = "gianni@example.ch", status = "New", language = "it" }));
        refusedNew.StatusCode.Should().Be(HttpStatusCode.BadRequest, await refusedNew.Content.ReadAsStringAsync());
        var tooLong = await club.Owner.PostAsync("/api/leads", Body(new { name = "Gianni Rossi", email = "gianni@example.ch", status = "New", language = "français" }));
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest, await tooLong.Content.ReadAsStringAsync());

        var marc = await LeadAsync(club, "Marc Dubois", "marc@example.ch");
        Language(await ReadAsync(club, marc)).Should().BeNull("nobody chose one: he follows the workspace's");
        var list = await Json(await club.Owner.GetAsync("/api/leads/all"), "the list");
        list.EnumerateArray().Single(l => l.GetProperty("id").GetGuid() == lea).TryGetProperty("language", out _).Should().BeTrue();
    }

    [Fact]
    public async Task TheWebsiteSaysWhichLanguageSomeoneSignedUpIn_AndAnOpenLeadTakesItOnlyWhenItHasNone()
    {
        await using var app = new App();
        var club = await ClubAsync(app);

        var emma = await Json(await club.Website.PostAsync("/api/webhook/leads", Body(new { name = "Emma Stone", email = "emma@example.com", language = "en" })),
            "Emma, from the English site", HttpStatusCode.Created);
        Language(emma).Should().Be("en", "someone who signs up on the English website starts as English");

        var gianni = await Json(await club.Website.PostAsync("/api/webhook/leads", Body(new { name = "Gianni Rossi", email = "gianni@example.ch", language = "it" })),
            "Gianni, in a language Cadence does not write in", HttpStatusCode.Created);
        Language(gianni).Should().BeNull("an unknown language is ignored, and he follows the workspace's");

        // Gianni signs up again, from the French site: his lead takes French, as it had none.
        await Json(await club.Website.PostAsync("/api/webhook/leads", Body(new { name = "Gianni Rossi", email = "gianni@example.ch", language = "fr" })),
            "Gianni again", HttpStatusCode.OK);
        Language(await ReadAsync(club, gianni.GetProperty("id").GetGuid())).Should().Be("fr");

        // Emma, whom the team then set to German, comes back from the English site: the team's choice stays.
        var emmaId = emma.GetProperty("id").GetGuid();
        await Json(await club.Owner.PutAsync($"/api/leads/{emmaId}", Body(new { language = "de" })), "the team sets her to German");
        await Json(await club.Website.PostAsync("/api/webhook/leads", Body(new { name = "Emma Stone", email = "emma@example.com", language = "en" })),
            "Emma again", HttpStatusCode.OK);
        Language(await ReadAsync(club, emmaId)).Should().Be("de", "a language already on the lead is kept");

        var tooLong = await club.Website.PostAsync("/api/webhook/leads", Body(new { name = "Zoé Blanc", email = "zoe@example.ch", language = "francais-suisse" }));
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest, "the field is at most eight characters");
    }

    [Fact]
    public async Task SomeoneWhoBooksAMeetingOnTheEnglishSite_StartsAsEnglish()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        var starts = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(16).AddHours(14), TimeSpan.Zero).ToOffset(TimeSpan.FromHours(1));
        var body = JsonSerializer.Serialize(new
        {
            organizationId = club.Org, bookingId = "bk_en_1", firstName = "Emma", lastName = "Stone", email = "emma@example.com",
            startsAt = starts.ToString("yyyy-MM-dd'T'HH:mm:sszzz"), durationMinutes = 45, language = "en", status = "booked",
        });
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(club.Secret), Encoding.UTF8.GetBytes($"{ts}.{body}"))).ToLowerInvariant();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/public/meetings") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Cadence-Timestamp", ts.ToString());
        request.Headers.Add("X-Cadence-Signature-256", signature);

        var receipt = await Json(await app.CreateClient().SendAsync(request), "the booking");
        receipt.GetProperty("leadCreated").GetBoolean().Should().BeTrue();
        Language(await ReadAsync(club, receipt.GetProperty("leadId").GetGuid())).Should().Be("en");
    }

    [Fact]
    public async Task TheMemberALeadBecomes_IsWrittenToInTheLeadsLanguage_AndTheWelcomeStartsInIt()
    {
        await using var app = new App();
        var club = await ClubAsync(app);

        // Emma reads English. Converted and welcomed without a language chosen: the welcome is in English, and so is she.
        var emma = await LeadAsync(club, "Emma Stone", "emma@example.com", "en");
        var emmaDeal = (await Json(await club.Owner.PostAsync($"/api/leads/{emma}/convert",
            Body(new { createContact = true, createDeal = true, dealName = "Membership Emma", dealAmount = 4800m })), "convert Emma")).GetProperty("dealId").GetGuid();
        // The deal page's welcome starts in it too.
        var offered = await Json(await club.Owner.GetAsync($"/api/deals/{emmaDeal}/onboarding/language"), "the language Emma's welcome starts in");
        (offered.GetProperty("language").GetString(), offered.GetProperty("fromLead").GetBoolean()).Should().Be(("en", true));
        await Json(await club.Owner.PostAsync($"/api/deals/{emmaDeal}/onboarding", Body(new { startUndetermined = true, addToClubMembers = true })),
            "welcome Emma", HttpStatusCode.Created);
        await app.DispatchOutboxAsync();
        JsonDocument.Parse(app.Hook.Bodies.Single()).RootElement.GetProperty("payload").GetProperty("language").GetString().Should().Be("en");
        (await app.Services.Read(db => db.ClubMembers.Single(m => m.Email == "emma@example.com"))).PreferredLanguage.Should().Be("en");

        // Max reads German, which the welcome is not written in: it goes in French, and the club writes to him in German.
        var max = await LeadAsync(club, "Max Muster", "max@example.ch", "de");
        var maxDeal = (await Json(await club.Owner.PostAsync($"/api/leads/{max}/convert",
            Body(new { createContact = true, createDeal = true, dealName = "Membership Max", dealAmount = 4800m })), "convert Max")).GetProperty("dealId").GetGuid();
        var forMax = await Json(await club.Owner.GetAsync($"/api/deals/{maxDeal}/onboarding/language"), "the language Max's welcome starts in");
        (forMax.GetProperty("language").GetString(), forMax.GetProperty("fromLead").GetBoolean())
            .Should().Be(("fr", false), "the welcome is not written in German: the workspace's");
        await Json(await club.Owner.PostAsync($"/api/deals/{maxDeal}/onboarding", Body(new { leadId = max, startUndetermined = true, language = "fr", addToClubMembers = true })),
            "welcome Max", HttpStatusCode.Created);
        await app.DispatchOutboxAsync();
        JsonDocument.Parse(app.Hook.Bodies.Last()).RootElement.GetProperty("payload").GetProperty("language").GetString().Should().Be("fr");
        (await app.Services.Read(db => db.ClubMembers.Single(m => m.Email == "max@example.ch"))).PreferredLanguage.Should().Be("de");

        // Léa has none: the workspace's welcome language, French.
        var lea = await LeadAsync(club, "Léa Favre", "lea@example.ch");
        var leaDeal = (await Json(await club.Owner.PostAsync($"/api/leads/{lea}/convert",
            Body(new { createContact = true, createDeal = true, dealName = "Membership Léa", dealAmount = 4800m })), "convert Léa")).GetProperty("dealId").GetGuid();
        await Json(await club.Owner.PostAsync($"/api/deals/{leaDeal}/onboarding", Body(new { startUndetermined = true, addToClubMembers = true })),
            "welcome Léa", HttpStatusCode.Created);
        (await app.Services.Read(db => db.ClubMembers.Single(m => m.Email == "lea@example.ch"))).PreferredLanguage.Should().Be("fr");
    }

    [Fact]
    public async Task TheInvitation_GoesOnlyToPeopleWhoReadItsLanguage_AndSaysHowManyReadAnother()
    {
        await using var app = new App();
        var club = await ClubAsync(app);
        await LeadAsync(club, "Léa Favre", "lea@example.ch", "fr");
        await LeadAsync(club, "Emma Stone", "emma@example.com", "en");
        await LeadAsync(club, "Paul Meier", "paul@example.ch");
        await LeadAsync(club, "Max Muster", "max@example.ch", "de");

        async Task<JsonElement> AudienceAsync(string? language) =>
            await Json(await club.Owner.PostAsync("/api/leads/newsletter/audience", Body(new { language })), $"who reads {language ?? "anything"}");
        static IEnumerable<string> Names(JsonElement people) => people.EnumerateArray().Select(p => p.GetProperty("name").GetString()!);

        var french = await AudienceAsync("fr");
        french.GetProperty("willReceive").GetInt32().Should().Be(2, "Léa reads French, and Paul follows the workspace's French");
        Names(french.GetProperty("recipients")).Should().BeEquivalentTo("Léa Favre", "Paul Meier");
        french.GetProperty("otherLanguage").GetInt32().Should().Be(2);
        french.GetProperty("leftOut").EnumerateArray().Select(p => p.GetProperty("reason").GetString()).Should().AllBe("other_language");

        var english = await AudienceAsync("en");
        english.GetProperty("willReceive").GetInt32().Should().Be(1);
        Names(english.GetProperty("recipients")).Should().Equal("Emma Stone");
        english.GetProperty("otherLanguage").GetInt32().Should().Be(3);

        (await AudienceAsync(null)).GetProperty("willReceive").GetInt32().Should().Be(4, "with no language asked, everyone");
        (await club.Owner.PostAsync("/api/leads/newsletter/audience", Body(new { language = "de" }))).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "the letter is French or English");

        // A workspace that welcomes in English: Paul follows it.
        await Json(await club.Owner.PutAsync("/api/onboarding/settings", Body(new { defaultLanguage = "en" })), "welcome in English");
        Names((await AudienceAsync("en")).GetProperty("recipients")).Should().BeEquivalentTo("Emma Stone", "Paul Meier");
    }
}
