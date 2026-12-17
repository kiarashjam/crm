using System.Net;
using System.Text.Json;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// When a lead may be converted, and how a conversion is taken back.
/// </summary>
/// <remarks>
/// A club's salesperson converted a lead before the member had signed and paid: the lead
/// locked, with the signature and the deposit still to record, and no way back. A workspace
/// can now ask for the signature and the deposit first (off unless it turns it on), a
/// conversion can be undone without deleting anything, and the phases of a converted lead
/// stay open.
/// </remarks>
public class LeadConversionTests
{
    private const string Signature = """{"contractSigned":"yes","signatureDate":"2026-11-22"}""";
    private const string Deposit = """{"depositStatus":"paid","paymentDate":"2026-11-23"}""";

    private static async Task<JsonElement> Json(HttpResponseMessage res, HttpStatusCode expected, string step)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(expected, $"{step}: {body}");
        return body.Length == 0 ? default : JsonDocument.Parse(body).RootElement.Clone();
    }

    private static Guid? IdOf(JsonElement lead, string name) =>
        lead.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetGuid() : null;

    private static async Task<(CustomWebApplicationFactory App, HttpClient Owner, Guid Org)> ClubAsync(bool convertNeedsDeposit = false)
    {
        var app = new CustomWebApplicationFactory();
        var (owner, ownerId) = await SignInAsync(app, $"owner-{Guid.NewGuid():N}@example.ch");
        var org = await CreateAsync(app, ownerId, "Pavillon 46");
        owner.In(org);
        if (convertNeedsDeposit)
            await Json(await owner.PutAsync($"/api/organizations/{org}/settings", Body(new { convertNeedsDeposit = true })), HttpStatusCode.OK, "ask for the deposit");
        return (app, owner, org);
    }

    private static async Task<Guid> LeadAsync(HttpClient client, string name = "Anna Muster") =>
        (await Json(await client.PostAsync("/api/leads", Body(new { name, email = $"anna.{Guid.NewGuid():N}@example.ch", status = "New" })),
            HttpStatusCode.OK, "create lead")).GetProperty("id").GetGuid();

    private static Task<HttpResponseMessage> Record(HttpClient client, Guid lead, string pipelineState) =>
        client.PutAsync($"/api/leads/{lead}", Body(new { pipelineState }));

    [Fact]
    public async Task TheRuleIsOffUntilAnOwnerOrAManagerTurnsItOn()
    {
        var (app, owner, org) = await ClubAsync();
        using var _app = app;
        var (rep, repId) = await SignInAsync(app, "rep@example.ch");
        await AddMemberAsync(app, org, repId, OrgMemberRole.Member);
        rep.In(org);

        (await Json(await owner.GetAsync($"/api/organizations/{org}"), HttpStatusCode.OK, "read workspace"))
            .GetProperty("convertNeedsDeposit").GetBoolean().Should().BeFalse("every workspace converts as it always has until it asks otherwise");

        (await rep.PutAsync($"/api/organizations/{org}/settings", Body(new { convertNeedsDeposit = true })))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "it decides when every lead here may become a customer");

        (await Json(await owner.PutAsync($"/api/organizations/{org}/settings", Body(new { convertNeedsDeposit = true })), HttpStatusCode.OK, "turn it on"))
            .GetProperty("convertNeedsDeposit").GetBoolean().Should().BeTrue();
        // Another setting saved on its own leaves it as it is.
        (await Json(await owner.PutAsync($"/api/organizations/{org}/settings", Body(new { locale = "fr-CH" })), HttpStatusCode.OK, "save another setting"))
            .GetProperty("convertNeedsDeposit").GetBoolean().Should().BeTrue();
        (await Json(await rep.GetAsync($"/api/organizations/{org}"), HttpStatusCode.OK, "a rep reads it"))
            .GetProperty("convertNeedsDeposit").GetBoolean().Should().BeTrue("the lead page needs it to say why Convert waits");

        (await Json(await owner.PutAsync($"/api/organizations/{org}/settings", Body(new { convertNeedsDeposit = false })), HttpStatusCode.OK, "turn it off"))
            .GetProperty("convertNeedsDeposit").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task AWorkspaceThatAsksConvertsOnlyOnceTheSignatureAndTheDepositAreRecorded()
    {
        var (app, owner, _) = await ClubAsync(convertNeedsDeposit: true);
        using var _app = app;
        var lead = await LeadAsync(owner);
        var request = new { createContact = true, createDeal = true, dealName = "Anna's membership" };

        var refused = await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(request)), HttpStatusCode.Conflict, "nothing recorded");
        refused.GetProperty("errorCode").GetString().Should().Be("Lead.NotReadyToConvert");

        (await Record(owner, lead, Signature)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(request)), HttpStatusCode.Conflict, "signed, not paid"))
            .GetProperty("errorCode").GetString().Should().Be("Lead.NotReadyToConvert");
        (await Json(await owner.GetAsync("/api/deals/all"), HttpStatusCode.OK, "list deals")).GetArrayLength()
            .Should().Be(0, "a refused conversion makes no deal");
        (await Json(await owner.GetAsync($"/api/leads/{lead}"), HttpStatusCode.OK, "read lead"))
            .GetProperty("isConverted").GetBoolean().Should().BeFalse();

        (await Record(owner, lead, Deposit)).StatusCode.Should().Be(HttpStatusCode.OK);
        var converted = await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(request)), HttpStatusCode.OK, "signed and paid");
        converted.GetProperty("dealId").GetGuid().Should().NotBeEmpty();
    }

    [Fact]
    public async Task AWorkspaceThatDoesNotAskConvertsStraightAway()
    {
        var (app, owner, _) = await ClubAsync();
        using var _app = app;
        var lead = await LeadAsync(owner);

        await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createContact = true })), HttpStatusCode.OK, "convert");
    }

    [Fact]
    public async Task AConversionIsUndoneWithoutDeletingAnything()
    {
        var (app, owner, _) = await ClubAsync();
        using var _app = app;
        var lead = await LeadAsync(owner);
        var converted = await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createContact = true, createDeal = true })),
            HttpStatusCode.OK, "convert");
        var (contact, deal) = (converted.GetProperty("contactId").GetGuid(), converted.GetProperty("dealId").GetGuid());

        var undone = await Json(await owner.PostAsync($"/api/leads/{lead}/unconvert", null), HttpStatusCode.OK, "undo");

        undone.GetProperty("id").GetGuid().Should().Be(lead);
        undone.GetProperty("isConverted").GetBoolean().Should().BeFalse();
        IdOf(undone, "convertedAtUtc").Should().BeNull();
        IdOf(undone, "convertedToDealId").Should().BeNull("the lead lets go of the deal");
        IdOf(undone, "convertedToContactId").Should().Be(contact, "the person is still this lead's contact");
        await Json(await owner.GetAsync($"/api/deals/{deal}"), HttpStatusCode.OK, "the deal stays");
        await Json(await owner.GetAsync($"/api/contacts/{contact}"), HttpStatusCode.OK, "the contact stays");

        // An open lead again: it is edited, and listed with the active ones.
        (await owner.PutAsync($"/api/leads/{lead}", Body(new { name = "Anna Muster-Keller" }))).StatusCode.Should().Be(HttpStatusCode.OK);
        var active = await Json(await owner.GetAsync("/api/leads?converted=active"), HttpStatusCode.OK, "list active leads");
        active.GetProperty("items").EnumerateArray().Select(l => l.GetProperty("id").GetGuid()).Should().Contain(lead);

        (await Json(await owner.PostAsync($"/api/leads/{lead}/unconvert", null), HttpStatusCode.Conflict, "undo twice"))
            .GetProperty("errorCode").GetString().Should().Be("Lead.NotConverted");
    }

    [Fact]
    public async Task ConvertedAgainIntoTheSameDealTheLeadNamesThatDeal()
    {
        var (app, owner, _) = await ClubAsync();
        using var _app = app;
        var lead = await LeadAsync(owner);
        var deal = (await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createContact = true, createDeal = true })),
            HttpStatusCode.OK, "convert")).GetProperty("dealId").GetGuid();
        await Json(await owner.PostAsync($"/api/leads/{lead}/unconvert", null), HttpStatusCode.OK, "undo");

        var again = await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createContact = true, existingDealId = deal })),
            HttpStatusCode.OK, "convert into the deal it had");

        again.GetProperty("dealId").GetGuid().Should().Be(deal);
        var read = await Json(await owner.GetAsync($"/api/leads/{lead}"), HttpStatusCode.OK, "read lead");
        read.GetProperty("isConverted").GetBoolean().Should().BeTrue();
        IdOf(read, "convertedToDealId").Should().Be(deal, "a deal chosen is remembered as one made is");
        (await Json(await owner.GetAsync("/api/deals/all"), HttpStatusCode.OK, "list deals")).GetArrayLength().Should().Be(1, "no second deal");
    }

    [Fact]
    public async Task TheTrailSaysWhoUndidAConversion()
    {
        var (app, owner, _) = await ClubAsync();
        using var _app = app;
        var lead = await LeadAsync(owner);
        await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createContact = true, createDeal = true })), HttpStatusCode.OK, "convert");
        await Json(await owner.PostAsync($"/api/leads/{lead}/unconvert", null), HttpStatusCode.OK, "undo");

        var trail = (await Json(await owner.GetAsync($"/api/audit?entityType=lead&entityId={lead}"), HttpStatusCode.OK, "read the trail"))
            .EnumerateArray().Select(r => (r.GetProperty("action").GetString(), r.GetProperty("summary").GetString())).ToList();

        trail.Should().Contain(("unconverted", "Conversion undone"));
        trail.Should().Contain(("converted", "Converted to a contact and a deal"));
        trail.FindIndex(t => t.Item1 == "unconverted").Should().BeLessThan(trail.FindIndex(t => t.Item1 == "converted"), "newest first");
    }

    [Fact]
    public async Task OnlyALeadOfThisWorkspaceAndOnlySomeoneWhoEditsRecordsUndoesIt()
    {
        var (app, owner, org) = await ClubAsync();
        using var _app = app;
        var lead = await LeadAsync(owner);
        await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createContact = true })), HttpStatusCode.OK, "convert");
        var (viewer, viewerId) = await SignInAsync(app, "viewer@example.ch");
        await AddMemberAsync(app, org, viewerId, OrgMemberRole.Viewer);
        var (stranger, strangerId) = await SignInAsync(app, "elsewhere@example.ch");
        stranger.In(await CreateAsync(app, strangerId, "Another club"));

        (await viewer.In(org).PostAsync($"/api/leads/{lead}/unconvert", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await stranger.PostAsync($"/api/leads/{lead}/unconvert", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await owner.PostAsync($"/api/leads/{Guid.NewGuid()}/unconvert", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await app.CreateClient().PostAsync($"/api/leads/{lead}/unconvert", null)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await Json(await owner.GetAsync($"/api/leads/{lead}"), HttpStatusCode.OK, "read lead"))
            .GetProperty("isConverted").GetBoolean().Should().BeTrue("none of them undid it");
    }

    [Fact]
    public async Task ThePhasesOfAConvertedLeadStayOpenAndNothingElseDoes()
    {
        var (app, owner, _) = await ClubAsync();
        using var _app = app;
        var lead = await LeadAsync(owner);
        (await Record(owner, lead, Signature)).StatusCode.Should().Be(HttpStatusCode.OK);
        var contact = (await Json(await owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createContact = true, createDeal = true })),
            HttpStatusCode.OK, "convert")).GetProperty("contactId").GetGuid();

        // The deposit comes in after the conversion.
        var saved = await Json(await Record(owner, lead, Deposit), HttpStatusCode.OK, "record the deposit");

        saved.GetProperty("isConverted").GetBoolean().Should().BeTrue();
        IdOf(saved, "convertedToContactId").Should().Be(contact);
        using (var pipeline = JsonDocument.Parse(saved.GetProperty("pipelineState").GetString()!))
        {
            pipeline.RootElement.GetProperty("depositStatus").GetString().Should().Be("paid");
            pipeline.RootElement.GetProperty("signatureDate").GetString().Should().Be("2026-11-22", "the step is merged into those recorded before");
        }

        (await Json(await owner.PutAsync($"/api/leads/{lead}", Body(new { name = "Someone Else" })), HttpStatusCode.Conflict, "rename a converted lead"))
            .GetProperty("errorCode").GetString().Should().Be("Lead.AlreadyConverted");
        (await owner.PutAsync($"/api/leads/{lead}", Body(new { pipelineState = Deposit, status = "Lost / Not Interested" })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "a phase sent with anything else is an edit of the lead");
        (await owner.PutAsync($"/api/leads/{lead}", Body(new { pipelineState = Deposit, phone = (string?)null })))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "taking a field off is an edit too");
        (await Json(await owner.GetAsync($"/api/leads/{lead}"), HttpStatusCode.OK, "read lead"))
            .GetProperty("name").GetString().Should().Be("Anna Muster");
    }
}
