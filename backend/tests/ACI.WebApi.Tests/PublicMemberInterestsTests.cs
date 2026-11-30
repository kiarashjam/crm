using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// Members choose their interests on the club's own website (Pavillon 46's member pages): the
/// website asks for the catalogue and posts what a member chose, each signed with the workspace's
/// onboarding secret as its meeting reports are. The member is named by their id here, the
/// website's account id from a handoff, or an email only one member has; what they chose replaces
/// what they had, once, and their history says so.
/// </summary>
public class PublicMemberInterestsTests
{
    private const string CataloguePath = "/api/public/member-interests/catalogue";
    private const string SetPath = "/api/public/member-interests";

    private static async Task<JsonElement> Json(HttpResponseMessage res, string step, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, $"{step} should answer {(int)expected}, got {(int)res.StatusCode}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private sealed record Club(CustomWebApplicationFactory App, HttpClient Owner, Guid Org, string Secret);

    private static async Task<Club> ClubAsync(CustomWebApplicationFactory app, bool interests = true)
    {
        var (owner, ownerId) = await SignInAsync(app, "owner@pavillon46.ch");
        var org = await CreateAsync(app, ownerId, "Pavillon 46");
        owner.In(org);
        var secret = (await Json(await owner.PostAsync("/api/onboarding/settings/secret", null), "secret")).GetProperty("secret").GetString()!;
        if (interests) await Json(await owner.PostAsync("/api/custom-fields/presets/interests", null), "interests set up");
        return new Club(app, owner, org, secret);
    }

    private static async Task<Guid> MemberAsync(Club club, string first, string last, string email) =>
        (await Json(await club.Owner.PostAsync("/api/members", Body(new { firstName = first, lastName = last, email, tier = "Gold", status = "Active" })),
            $"member {first}")).GetProperty("id").GetGuid();

    /// <summary>Posts as the website does: signed with the secret over "{timestamp}.{body}".</summary>
    private static Task<HttpResponseMessage> PostAsync(Club club, string path, object body, string? secret = null, long? timestamp = null)
    {
        var text = body as string ?? JsonSerializer.Serialize(body, Workspaces.Json);
        var ts = timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signature = "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret ?? club.Secret), Encoding.UTF8.GetBytes($"{ts}.{text}"))).ToLowerInvariant();
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
        request.Headers.Add("X-Cadence-Timestamp", ts.ToString());
        request.Headers.Add("X-Cadence-Signature-256", signature);
        return club.App.CreateClient().SendAsync(request);
    }

    private static async Task<List<string>> InterestsOfAsync(Club club, Guid member)
    {
        var values = await Json(await club.Owner.GetAsync($"/api/custom-fields/values?entityType=member&recordId={member}"), "the member's values");
        return values.TryGetProperty("interests", out var interests) ? interests.EnumerateArray().Select(i => i.GetString()!).ToList() : new List<string>();
    }

    private static async Task<List<JsonElement>> HistoryOfAsync(Club club, Guid member) =>
        (await Json(await club.Owner.GetAsync($"/api/audit?entityType=member&entityId={member}"), "the member's history")).EnumerateArray().ToList();

    private static List<string> Texts(JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!).ToList();

    [Fact]
    public async Task TheCatalogue_IsTheInterestsInTheirFamilies_AndEmptyWhenTheClubHasNone()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app, interests: false);

        var none = await Json(await PostAsync(club, CataloguePath, new { organizationId = club.Org }), "no interests yet");
        none.GetProperty("key").GetString().Should().Be("interests");
        none.GetProperty("label").ValueKind.Should().Be(JsonValueKind.Null);
        none.GetProperty("families").GetArrayLength().Should().Be(0);
        none.GetProperty("options").GetArrayLength().Should().Be(0);

        await Json(await club.Owner.PostAsync("/api/custom-fields/presets/interests", null), "interests set up");
        // An option the club added in no family comes after the families.
        var field = (await Json(await club.Owner.GetAsync("/api/custom-fields?entityType=member"), "fields")).EnumerateArray().Single();
        var options = Texts(field.GetProperty("options")).Append("Bridge").ToArray();
        await Json(await club.Owner.PutAsync($"/api/custom-fields/{field.GetProperty("id").GetGuid()}", Body(new { options })), "Bridge added");

        var catalogue = await Json(await PostAsync(club, CataloguePath, new { organizationId = club.Org }), "the catalogue");
        catalogue.GetProperty("label").GetString().Should().Be("Interests");
        var families = catalogue.GetProperty("families").EnumerateArray().ToList();
        families.Select(f => f.GetProperty("name").GetString()).Should().Equal("Sport & Wellness", "Lifestyle", "Culture & Travel", "Business & Engagement");
        Texts(families[0].GetProperty("options")).Should().StartWith(new[] { "Golf", "Tennis & padel" }).And.HaveCount(8);
        Texts(catalogue.GetProperty("otherOptions")).Should().Equal("Bridge");
        catalogue.GetProperty("options").GetArrayLength().Should().Be(25);
        catalogue.GetProperty("member").ValueKind.Should().Be(JsonValueKind.Null, "no member was named");
    }

    [Fact]
    public async Task AMembersInterests_ReplaceWhatTheyHad_Once_AndTheirHistorySaysWhoAndWhen()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var lea = await MemberAsync(club, "Léa", "Favre", "lea@example.ch");
        (await club.Owner.PutAsync("/api/custom-fields/values", Body(new { entityType = "member", recordId = lea, values = new { interests = new[] { "Golf", "Cigars & spirits" } } })))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Spelled loosely, repeated, out of order: kept as the catalogue spells it, once, in its order.
        var receipt = await Json(await PostAsync(club, SetPath, new
        {
            organizationId = club.Org, memberId = lea, interests = new[] { "wine", "GOLF", "Talks & conferences", "Wine", " " },
        }), "her choice");
        receipt.GetProperty("result").GetString().Should().Be("updated");
        receipt.GetProperty("memberId").GetGuid().Should().Be(lea);
        Texts(receipt.GetProperty("interests")).Should().Equal("Golf", "Wine", "Talks & conferences");
        Texts(receipt.GetProperty("added")).Should().Equal("Wine", "Talks & conferences");
        Texts(receipt.GetProperty("removed")).Should().Equal("Cigars & spirits");
        (await InterestsOfAsync(club, lea)).Should().Equal("Golf", "Wine", "Talks & conferences");

        var line = (await HistoryOfAsync(club, lea)).Should().ContainSingle(l => l.GetProperty("summary").GetString()!.Contains("website")).Subject;
        line.GetProperty("summary").GetString().Should().Be("Interests changed on the website: added Wine, Talks & conferences; removed Cigars & spirits");
        line.GetProperty("actorName").GetString().Should().Be("Léa Favre (club website)");
        line.GetProperty("action").GetString().Should().Be("updated");
        line.GetProperty("createdAtUtc").GetDateTime().Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromMinutes(1));

        // The website sends it again (its own retry): nothing changes, and the history has one line.
        var again = await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = lea, interests = new[] { "Talks & conferences", "Golf", "Wine" } }), "again");
        again.GetProperty("result").GetString().Should().Be("unchanged");
        Texts(again.GetProperty("interests")).Should().Equal("Golf", "Wine", "Talks & conferences");
        (await HistoryOfAsync(club, lea)).Count(l => l.GetProperty("summary").GetString()!.Contains("website")).Should().Be(1);

        // And with the catalogue the member saw: what she has chosen.
        var catalogue = await Json(await PostAsync(club, CataloguePath, new { organizationId = club.Org, memberId = lea }), "her catalogue");
        catalogue.GetProperty("member").GetProperty("memberId").GetGuid().Should().Be(lea);
        Texts(catalogue.GetProperty("member").GetProperty("interests")).Should().Equal("Golf", "Wine", "Talks & conferences");

        // None at all is a choice too.
        var cleared = await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = lea, interests = Array.Empty<string>() }), "none");
        Texts(cleared.GetProperty("removed")).Should().Equal("Golf", "Wine", "Talks & conferences");
        (await InterestsOfAsync(club, lea)).Should().BeEmpty();
    }

    [Fact]
    public async Task AnOptionNotInTheCatalogue_IsRefused_AndNothingChanges()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var lea = await MemberAsync(club, "Léa", "Favre", "lea@example.ch");
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = lea, interests = new[] { "Golf" } }), "golf");

        var refused = await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = lea, interests = new[] { "Wine", "Polo", "Bridge" } }),
            "unknown options", HttpStatusCode.BadRequest);
        refused.GetProperty("detail").GetString().Should().Be("Not in the catalogue: Polo, Bridge. Nothing was changed.");
        refused.GetProperty("errorCode").GetString().Should().Be("MemberInterests.UnknownOption");
        (await InterestsOfAsync(club, lea)).Should().Equal("Golf");

        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = lea }), "no interests sent", HttpStatusCode.BadRequest);
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, interests = new[] { "Wine" } }), "no member named", HttpStatusCode.BadRequest);
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = lea, interests = new object[] { 42 } }), "not texts", HttpStatusCode.BadRequest);
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, email = "not an address", interests = new[] { "Wine" } }), "a bad email", HttpStatusCode.BadRequest);
        (await InterestsOfAsync(club, lea)).Should().Equal("Golf");
    }

    [Fact]
    public async Task AMemberIsNamedByTheirId_TheirAccountFromAHandoff_OrAnEmailOnlyTheyHave_AndNeverGuessed()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var lea = await MemberAsync(club, "Léa", "Favre", "lea@example.ch");
        var marc = await MemberAsync(club, "Marc", "Rochat", "home@rochat.ch");
        var anne = await MemberAsync(club, "Anne", "Rochat", "HOME@rochat.ch");
        // The website opened Léa's account when she was handed over, and told the CRM its id.
        using (var scope = app.Services.CreateScope())
        {
            await using var db = scope.ServiceProvider.EveryWorkspace();
            db.DealOnboardings.Add(new DealOnboarding
            {
                Id = Guid.NewGuid(), OrganizationId = club.Org, DealId = Guid.NewGuid(), ClubMemberId = lea, Name = "Léa Favre",
                Email = "lea@example.ch", ExternalAccountId = "p46-acc-981", Status = OnboardingStatuses.AccountReady,
                CreatedAtUtc = DateTime.UtcNow, UpdatedAtUtc = DateTime.UtcNow, Version = Guid.NewGuid(),
            });
            await db.SaveChangesAsync();
        }

        Texts((await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, accountId = "p46-acc-981", interests = new[] { "Golf" } }), "by account"))
            .GetProperty("interests")).Should().Equal("Golf");
        (await InterestsOfAsync(club, lea)).Should().Equal("Golf");

        var byEmail = await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, email = " LEA@example.ch ", interests = new[] { "Wine" } }), "by email");
        byEmail.GetProperty("memberId").GetGuid().Should().Be(lea);

        // The id decides when it is sent, whatever email comes with it.
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = marc, email = "lea@example.ch", interests = new[] { "Philanthropy" } }), "by id");
        (await InterestsOfAsync(club, marc)).Should().Equal("Philanthropy");
        (await InterestsOfAsync(club, lea)).Should().Equal("Wine");

        // A couple sharing an address: which of them is not guessed.
        var ambiguous = await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, email = "home@rochat.ch", interests = new[] { "Golf" } }),
            "a shared email", HttpStatusCode.Conflict);
        ambiguous.GetProperty("detail").GetString().Should().Contain("send memberId");
        (await InterestsOfAsync(club, anne)).Should().BeEmpty();
        (await InterestsOfAsync(club, marc)).Should().Equal("Philanthropy");

        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = Guid.NewGuid(), interests = new[] { "Golf" } }), "no such member", HttpStatusCode.NotFound);
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, accountId = "p46-acc-000", interests = new[] { "Golf" } }), "no such account", HttpStatusCode.NotFound);
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, email = "nobody@example.ch", interests = new[] { "Golf" } }), "no such email", HttpStatusCode.NotFound);
        await Json(await PostAsync(club, CataloguePath, new { organizationId = club.Org, email = "home@rochat.ch" }), "a shared email's catalogue", HttpStatusCode.Conflict);

        // Another club's member is no member here.
        var (other, otherId) = await SignInAsync(app, "owner@elsewhere.ch");
        var otherOrg = await CreateAsync(app, otherId, "Elsewhere");
        other.In(otherOrg);
        var stranger = (await Json(await other.PostAsync("/api/members", Body(new { firstName = "Paul", lastName = "Meier", email = "paul@example.ch", tier = "Gold", status = "Active" })),
            "a member elsewhere")).GetProperty("id").GetGuid();
        await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = stranger, interests = new[] { "Golf" } }), "another club's member", HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AClubWithoutInterests_CannotTakeAChoice()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app, interests: false);
        var lea = await MemberAsync(club, "Léa", "Favre", "lea@example.ch");
        var refused = await Json(await PostAsync(club, SetPath, new { organizationId = club.Org, memberId = lea, interests = new[] { "Golf" } }), "no field", HttpStatusCode.NotFound);
        refused.GetProperty("errorCode").GetString().Should().Be("MemberInterests.Field.NotFound");
    }

    [Fact]
    public async Task AnythingNotSignedWithTheSecret_WithinTenMinutes_IsRefusedWithoutAWord()
    {
        await using var app = new CustomWebApplicationFactory();
        var club = await ClubAsync(app);
        var lea = await MemberAsync(club, "Léa", "Favre", "lea@example.ch");
        var body = JsonSerializer.Serialize(new { organizationId = club.Org, memberId = lea, interests = new[] { "Golf" } }, Workspaces.Json);

        async Task Refused(HttpResponseMessage res, string why)
        {
            res.StatusCode.Should().Be(HttpStatusCode.Unauthorized, why);
            var said = await res.Content.ReadAsStringAsync();
            said.Should().NotContain("detail", $"{why}: nothing is said").And.NotContain("secret").And.NotContain("organization");
        }

        foreach (var path in new[] { SetPath, CataloguePath })
        {
            await Refused(await PostAsync(club, path, body, secret: "not the secret"), $"{path}: another secret");
            await Refused(await PostAsync(club, path, body, timestamp: DateTimeOffset.UtcNow.AddMinutes(-11).ToUnixTimeSeconds()), $"{path}: eleven minutes old");
            await Refused(await PostAsync(club, path, body, timestamp: DateTimeOffset.UtcNow.AddMinutes(11).ToUnixTimeSeconds()), $"{path}: from the future");
            await Refused(await PostAsync(club, path, body.Replace(club.Org.ToString(), Guid.NewGuid().ToString())), $"{path}: no such workspace");
            await Refused(await PostAsync(club, path, "not json"), $"{path}: not even JSON");
            var unsigned = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
            await Refused(await app.CreateClient().SendAsync(unsigned), $"{path}: unsigned");
            var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var tampered = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.Replace("Golf", "Wine"), Encoding.UTF8, "application/json") };
            tampered.Headers.Add("X-Cadence-Timestamp", ts.ToString());
            tampered.Headers.Add("X-Cadence-Signature-256", WebhookSigning.Sign(club.Secret, ts, body));
            await Refused(await app.CreateClient().SendAsync(tampered), $"{path}: changed after signing");
        }

        // A workspace that never made a secret refuses everyone, however they sign.
        var (_, strangerId) = await SignInAsync(app, "owner@nosecret.ch");
        var bare = await CreateAsync(app, strangerId, "No secret");
        await Refused(await PostAsync(club, CataloguePath, new { organizationId = bare }, secret: ""), "a workspace with no secret");

        (await InterestsOfAsync(club, lea)).Should().BeEmpty();
        (await HistoryOfAsync(club, lea)).Should().NotContain(l => l.GetProperty("summary").GetString()!.Contains("website"));

        // Within ten minutes it is taken.
        await Json(await PostAsync(club, SetPath, body, timestamp: DateTimeOffset.UtcNow.AddMinutes(-9).ToUnixTimeSeconds()), "nine minutes old");
        (await InterestsOfAsync(club, lea)).Should().Equal("Golf");
    }
}
