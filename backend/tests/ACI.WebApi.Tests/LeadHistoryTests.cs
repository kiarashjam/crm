using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// A lead's history on its own page: who changed what, from what to what, and when.
/// </summary>
/// <remarks>
/// <para>
/// The audit trail already said "Updated phone and email" and "Assigned to Sarah"; the club
/// asked to see what the phone was and became, and who had the lead before. A lead's edits
/// now keep each field's value before and after, and its page reads them from the audit
/// trail, whoever may see the lead, a read-only teammate included.
/// </para>
/// <para>
/// Those values are about a person, so an erasure takes them off the person's own lines and
/// replaces their name where another lead's line names them ("referred by").
/// </para>
/// </remarks>
public class LeadHistoryTests
{
    private sealed record Line(string Action, string Summary, List<(string Field, string? From, string? To)> Changes);

    private static async Task<JsonElement> ReadJson(HttpResponseMessage res, string step)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{step} should succeed — got {(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The lead's lines, newest first, as its page reads them.</summary>
    private static async Task<List<Line>> HistoryAsync(HttpClient client, Guid leadId)
    {
        var rows = await ReadJson(await client.GetAsync($"/api/audit?entityType=lead&entityId={leadId}"), "read the lead's history");
        return rows.EnumerateArray().Select(r => new Line(
            r.GetProperty("action").GetString()!,
            r.GetProperty("summary").GetString()!,
            r.TryGetProperty("changes", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(x => (x.GetProperty("field").GetString()!, Text(x, "from"), Text(x, "to"))).ToList()
                : new List<(string, string?, string?)>())).ToList();
    }

    private static async Task<Guid> CreateLeadAsync(HttpClient client, string name, string email, string? phone = null)
    {
        var lead = await ReadJson(await client.PostAsync("/api/leads", Body(new { name, email, phone, status = "New" })), "create lead");
        return lead.GetProperty("id").GetGuid();
    }

    private static async Task PutAsync(HttpClient client, string url, object body) =>
        await ReadJson(await client.PutAsync(url, Body(body)), $"PUT {url}");

    [Fact]
    public async Task AnEditKeepsWhatEachFieldWasAndBecame_AndTheStatusAndOwnerSayFromWhom()
    {
        using var factory = new CustomWebApplicationFactory();
        var (pierre, pierreId) = await SignInAsync(factory, "pierre@example.ch");
        var org = await CreateAsync(factory, pierreId, "Pavillon46");
        var (_, sarahId) = await SignInAsync(factory, "sarah@example.ch");
        await AddMemberAsync(factory, org, sarahId, OrgMemberRole.Manager);
        var client = pierre.In(org);

        var id = await CreateLeadAsync(client, "Inès Moreau", "ines@example.ch", "+41 79 111 22 33");
        await PutAsync(client, $"/api/leads/{id}", new { phone = "+41 78 222 33 44", email = "ines.moreau@example.ch" });
        await PutAsync(client, $"/api/leads/{id}", new { status = "Contacted" });
        await PutAsync(client, $"/api/leads/{id}/assign", new { assignedToUserId = sarahId });
        await PutAsync(client, $"/api/leads/{id}/assign", new { assignedToUserId = pierreId });

        var history = await HistoryAsync(client, id);

        history.Select(l => l.Action).Should().Equal("assigned", "assigned", "status_changed", "updated", "created");
        history[0].Changes.Should().Equal(("owner", "sarah@example.ch", "pierre@example.ch"));
        history[1].Changes.Should().Equal(("owner", null, "sarah@example.ch"));
        history[2].Changes.Should().Equal(("status", "New", "Contacted"));
        history[3].Changes.Should().Equal(
            ("email", "ines@example.ch", "ines.moreau@example.ch"),
            ("phone", "+41 79 111 22 33", "+41 78 222 33 44"));
        history[3].Summary.Should().Be("Updated email and phone", "the summary still reads on its own, on the Audit page");
        history[4].Changes.Should().BeEmpty("a new lead's line says it was created, nothing more");
    }

    [Fact]
    public async Task LinksReadAsNames_ThePipelineAsItsSteps_AndLongTextIsShortened()
    {
        using var factory = new CustomWebApplicationFactory();
        var (pierre, pierreId) = await SignInAsync(factory, "pierre@example.ch");
        var client = pierre.In(await CreateAsync(factory, pierreId, "Pavillon46"));
        var id = await CreateLeadAsync(client, "Jordan Lee", "jordan@example.ch");

        var company = await ReadJson(await client.PostAsync("/api/companies", Body(new { name = "Lutry Wines" })), "create company");
        var referrer = await ReadJson(await client.PostAsync("/api/contacts", Body(new { name = "Marc Favre", email = "marc@example.ch" })), "create contact");

        await PutAsync(client, $"/api/leads/{id}", new { companyId = company.GetProperty("id").GetGuid() });
        await PutAsync(client, $"/api/leads/{id}/referral", new { contactId = referrer.GetProperty("id").GetGuid() });
        await PutAsync(client, $"/api/leads/{id}", new { description = new string('x', 300) });
        await PutAsync(client, $"/api/leads/{id}", new { pipelineState = "{\"outreachStatus\":\"contacted\",\"outreachDate\":\"2026-12-01\"}" });
        await PutAsync(client, $"/api/leads/{id}", new { leadScore = 77 });

        var changes = (await HistoryAsync(client, id)).Where(l => l.Action == "updated").SelectMany(l => l.Changes).ToList();

        changes.Should().ContainSingle(c => c.Field == "company").Which.To.Should().Be("Lutry Wines", "a link reads as the record's name, never its id");
        changes.Should().ContainSingle(c => c.Field == "referredBy").Which.Should().Be(("referredBy", null, "Marc Favre"));
        var description = changes.Single(c => c.Field == "description").To!;
        description.Length.Should().Be(AuditChanges.MaxValueLength, "a long text is shortened, not kept whole");
        description.Should().EndWith("…");
        changes.Should().Contain(("pipeline.outreachStatus", null, "contacted"));
        changes.Should().Contain(("pipeline.outreachDate", null, "2026-12-01"));
        changes.Should().ContainSingle(c => c.Field == "score").Which.To.Should().Be("77", "a score a person typed is an edit");
    }

    [Fact]
    public async Task WhoeverMaySeeTheLeadSeesItsHistory_AndNobodyElse()
    {
        using var factory = new CustomWebApplicationFactory();
        var (pierre, pierreId) = await SignInAsync(factory, "pierre@example.ch");
        var org = await CreateAsync(factory, pierreId, "Pavillon46");
        var (viewer, viewerId) = await SignInAsync(factory, "miguel@example.ch");
        await AddMemberAsync(factory, org, viewerId, OrgMemberRole.Viewer);
        var id = await CreateLeadAsync(pierre.In(org), "Anna Keller", "anna@example.ch", "079 123 45 67");
        await PutAsync(pierre.In(org), $"/api/leads/{id}", new { phone = "079 765 43 21" });

        var seen = await HistoryAsync(viewer.In(org), id);
        seen[0].Changes.Should().Equal(new[] { ("phone", (string?)"079 123 45 67", (string?)"079 765 43 21") }, "a read-only teammate sees the whole history");
        (await viewer.In(org).PutAsync($"/api/leads/{id}", Body(new { phone = "000" }))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "and still cannot change the lead");

        var (stranger, strangerId) = await SignInAsync(factory, "other@example.ch");
        var elsewhere = await CreateAsync(factory, strangerId, "Another club");
        (await HistoryAsync(stranger.In(elsewhere), id)).Should().BeEmpty("a lead id from another workspace opens nothing");
        stranger.DefaultRequestHeaders.Remove("X-Organization-Id");
        (await HistoryAsync(stranger, id)).Should().BeEmpty("nor does it from a personal workspace");
        (await factory.CreateClient().GetAsync($"/api/audit?entityType=lead&entityId={id}")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task AnErasureTakesTheValuesOffTheirLines_AndTheirNameOutOfOthers()
    {
        var (factory, client, s) = await PersonDataTests.ClubAsync();
        using var _ = factory;

        // Anna's phone changes on her lead; Bob's lead records that Anna referred him.
        await PutAsync(client, $"/api/leads/{s.LeadId}", new { phone = "079 765 43 21" });
        await PutAsync(client, $"/api/leads/{s.BobLeadId}/referral", new { contactId = s.ContactId });
        (await HistoryAsync(client, s.LeadId)).SelectMany(l => l.Changes).Should().Contain(("phone", "079 123 45 67", "079 765 43 21"));
        (await HistoryAsync(client, s.BobLeadId)).SelectMany(l => l.Changes).Should().Contain(("referredBy", null, "Anna Keller"));

        var erased = await client.PostAsync("/api/privacy/erasure", Body(new
        {
            leadIds = new[] { s.LeadId }, contactIds = new[] { s.ContactId }, memberIds = new[] { s.MemberId }, applicationIds = new[] { s.ApplicationId },
            confirm = "ERASE",
        }));
        erased.StatusCode.Should().Be(HttpStatusCode.OK, await erased.Content.ReadAsStringAsync());

        await using var db = factory.Services.EveryWorkspace();
        var lines = await db.AuditEvents.Where(e => e.OrganizationId == s.Org).ToListAsync();
        lines.Where(e => e.EntityId == s.LeadId).Should().NotBeEmpty()
            .And.OnlyContain(e => e.Changes == null, "the values her own lead's edits kept go with her");
        lines.Where(e => e.EntityId == s.LeadId && e.Action == "updated").Should().Contain(e => e.Summary == "Updated phone", "the line still says what changed");
        lines.Should().NotContain(e => e.Changes != null && (e.Changes.Contains("079 ") || e.Changes.Contains("Keller") || e.Changes.Contains("anna.keller@")));

        var bob = lines.Single(e => e.EntityId == s.BobLeadId && e.Summary == "Updated referred by");
        AuditChanges.Read(bob.Changes).Should().Equal(new AuditChange("referredBy", null, "Erased member 1"));
    }
}
