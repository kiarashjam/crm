using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Repositories;
using ACI.WebApi.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// A private deal is hidden from the other salespeople everywhere, not only in the
/// deal list, and saved forecasts — which count private deals — are a manager's.
/// </summary>
public class PrivateDealsTests
{
    private sealed record Team(CustomWebApplicationFactory Factory, HttpClient Owner, Guid OwnerId, HttpClient Rep, Guid RepId, Guid Org);

    private static async Task<Team> TeamAsync(CustomWebApplicationFactory factory)
    {
        var (owner, ownerId) = await SignInAsync(factory, "owner@example.ch");
        var org = await CreateAsync(factory, ownerId, "Pavillon46");
        owner.In(org);
        var (rep, repId) = await SignInAsync(factory, "rep@example.ch");
        await AddMemberAsync(factory, org, repId, OrgMemberRole.Member);
        rep.In(org);
        return new Team(factory, owner, ownerId, rep, repId, org);
    }

    private static async Task<Guid> DealAsync(Team team, bool isPrivate, string value, Guid? companyId = null, DateTime? closes = null)
    {
        using var scope = team.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var deal = new Deal
        {
            Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, AssigneeId = team.OwnerId, Name = isPrivate ? "Secret" : "Open",
            Value = value, Currency = "CHF", Probability = 50, IsPrivate = isPrivate, CompanyId = companyId, CreatedAtUtc = DateTime.UtcNow,
            ExpectedCloseDateUtc = closes,
        };
        db.Deals.Add(deal);
        await db.SaveChangesAsync();
        return deal.Id;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res, string step)
    {
        var body = await res.Content.ReadAsStringAsync();
        res.StatusCode.Should().Be(HttpStatusCode.OK, $"{step} should succeed — got {(int)res.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    private static decimal PipelineTotal(JsonElement rows) => rows.EnumerateArray().Sum(r => r.GetProperty("value").GetDecimal());

    [Fact]
    public async Task ReportsAndCompanyTotalsLeaveOutWhatTheRepCannotSee()
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        Guid companyId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var company = new Company { Id = Guid.NewGuid(), Name = "Acme", UserId = team.OwnerId, OrganizationId = team.Org, CreatedAtUtc = DateTime.UtcNow };
            db.Companies.Add(company);
            await db.SaveChangesAsync();
            companyId = company.Id;
        }
        await DealAsync(team, isPrivate: false, "1000", companyId);
        await DealAsync(team, isPrivate: true, "50000", companyId);

        PipelineTotal(await Json(await team.Owner.GetAsync("/api/reporting/pipeline-by-assignee"), "owner's report")).Should().Be(51000);
        PipelineTotal(await Json(await team.Rep.GetAsync("/api/reporting/pipeline-by-assignee"), "rep's report"))
            .Should().Be(1000, "the report read deals directly and counted the private one");
        var repCompany = (await Json(await team.Rep.GetAsync("/api/companies/stats"), "rep's company stats"))[0];
        repCompany.GetProperty("dealCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task WhatHangsOffAPrivateDealIsAsHiddenAsTheDeal()
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var deal = await DealAsync(team, isPrivate: true, "50000");
        await Json(await team.Owner.PostAsync($"/api/deals/{deal}/line-items", Body(new { name = "Plan", quantity = 1, unitPrice = 50000 })), "owner adds a line");

        (await team.Rep.GetAsync($"/api/deals/{deal}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await team.Rep.GetAsync($"/api/deals/{deal}/line-items")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await team.Rep.GetAsync($"/api/attachments?entityType=deal&recordId={deal}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await team.Rep.GetAsync($"/api/custom-fields/values?entityType=deal&recordId={deal}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task ItsFilesAreTakenOffOnlyByWhoeverMaySeeIt()
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var deal = await DealAsync(team, isPrivate: true, "50000");
        var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var id = (await Json(await team.Owner.PostAsync("/api/attachments", new MultipartFormDataContent
        {
            { file, "file", "offer.pdf" }, { new StringContent("deal"), "entityType" }, { new StringContent(deal.ToString()), "recordId" },
        }), "the owner adds a file")).GetProperty("id").GetGuid();

        var refused = await team.Rep.DeleteAsync($"/api/attachments/{id}");
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Attachment.NotFound", "as for a file that does not exist");
        (await Json(await team.Owner.GetAsync($"/api/attachments?entityType=deal&recordId={deal}"), "the owner's files")).GetArrayLength().Should().Be(1);

        (await team.Owner.DeleteAsync($"/api/attachments/{id}")).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // ── its contracts ────────────────────────────────────────────────────────

    /// <summary>
    /// A private deal of this person's that a lead became, with a contract drafted on the lead
    /// before there was a deal, which names only the lead, and one drafted on the deal.
    /// </summary>
    private static async Task<(Guid Lead, Guid Deal, Guid OnLead, Guid OnDeal)> WithContractsAsync(HttpClient maker, Guid? assigneeId = null)
    {
        var lead = (await Json(await maker.PostAsync("/api/leads", Body(new { name = "Anna Muster", email = "anna@example.ch", status = "New" })), "add a lead")).GetProperty("id").GetGuid();
        var onLead = await DraftAsync(maker, new { leadId = lead });
        var deal = (await Json(await maker.PostAsync($"/api/leads/{lead}/convert", Body(new { createDeal = true, dealName = "Gold", dealAmount = 50000 })), "the lead becomes a deal"))
            .GetProperty("dealId").GetGuid();
        await Json(await maker.PutAsync($"/api/deals/{deal}", Body(new { isPrivate = true, assigneeId })), "a private one");
        return (lead, deal, onLead, await DraftAsync(maker, new { dealId = deal }));
    }

    private static async Task<Guid> DraftAsync(HttpClient who, object on) =>
        (await Json(await who.PostAsync("/api/contracts/draft", Body(on)), "draft a contract")).GetProperty("id").GetGuid();

    private static MultipartFormDataContent SignedCopy(string of, Guid id)
    {
        var file = new ByteArrayContent("%PDF-1.4"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        return new MultipartFormDataContent { { file, "file", "signed.pdf" }, { new StringContent(id.ToString()), of } };
    }

    /// <summary>What each address of one contract answers this person, with the words of a refusal.</summary>
    private static async Task<List<string>> AnswersAsync(HttpClient who, Guid contract)
    {
        var asked = new (HttpMethod Method, string Address, HttpContent? Body)[]
        {
            (HttpMethod.Get, $"{contract}", null),
            (HttpMethod.Get, $"{contract}/pdf", null),
            (HttpMethod.Put, $"{contract}", Body(new { title = "Mine now" })),
            (HttpMethod.Post, $"{contract}/send", null),
            (HttpMethod.Post, $"{contract}/send?resend=true", null),
            (HttpMethod.Post, $"{contract}/countersign", Body(new { signatureName = "Another Colleague", agreed = true })),
            (HttpMethod.Post, $"{contract}/resend-copy", null),
            (HttpMethod.Post, $"{contract}/void", Body(new { reason = "Not ours" })),
            (HttpMethod.Post, "signed-copy", SignedCopy("contractId", contract)),
        };
        var answers = new List<string>();
        foreach (var (method, address, body) in asked)
        {
            var res = await who.SendAsync(new HttpRequestMessage(method, $"/api/contracts/{address}") { Content = body });
            var words = res.IsSuccessStatusCode ? "" : JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.GetProperty("detail").GetString();
            answers.Add($"{method} {address.Replace($"{contract}", "it")}: {(int)res.StatusCode} {words}");
        }
        return answers;
    }

    [Fact]
    public async Task ItsContractsAnswerAsOnesThatDoNotExist_OnEveryAddress()
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var (lead, _, onLead, onDeal) = await WithContractsAsync(team.Owner);

        var unknown = await AnswersAsync(team.Rep, Guid.NewGuid());
        unknown.Should().OnlyContain(a => a.EndsWith(": 404 The contract was not found"));
        foreach (var contract in new[] { onDeal, onLead })
            (await AnswersAsync(team.Rep, contract)).Should().BeEquivalentTo(unknown, o => o.WithStrictOrdering());
        (await Json(await team.Rep.GetAsync($"/api/contracts/for-lead/{lead}"), "rep's contracts of the lead")).GetArrayLength().Should().Be(0);

        // And nothing was done to them.
        foreach (var contract in (await Json(await team.Owner.GetAsync($"/api/contracts/for-lead/{lead}"), "the owner's")).EnumerateArray())
        {
            contract.GetProperty("status").GetString().Should().Be("draft");
            contract.GetProperty("events").EnumerateArray().Select(e => e.GetProperty("type").GetString()).Should().Equal("created");
        }
    }

    [Theory]
    [InlineData("whoever made it")]
    [InlineData("whom it is given to")]
    [InlineData("a manager, who sees every deal")]
    public async Task WhoeverMaySeeItDoesEverythingWithItsContracts(string who)
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var (manager, managerId) = await SignInAsync(factory, "manager@example.ch");
        await AddMemberAsync(factory, team.Org, managerId, OrgMemberRole.Manager);
        manager.In(team.Org);
        var (maker, givenTo, person) = who switch
        {
            "whoever made it" => (team.Rep, (Guid?)null, team.Rep),
            "whom it is given to" => (team.Owner, team.RepId, team.Rep),
            _ => (team.Owner, null, manager),
        };
        var (lead, deal, onLead, onDeal) = await WithContractsAsync(maker, givenTo);

        foreach (var list in new[] { $"for-lead/{lead}", $"for-deal/{deal}" })
            (await Json(await person.GetAsync($"/api/contracts/{list}"), list)).EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().BeEquivalentTo([onDeal, onLead]);
        using var anon = factory.CreateClient();
        foreach (var contract in new[] { onLead, onDeal })
        {
            await Json(await person.GetAsync($"/api/contracts/{contract}"), "read");
            (await person.GetAsync($"/api/contracts/{contract}/pdf")).StatusCode.Should().Be(HttpStatusCode.OK);
            await Json(await person.PutAsync($"/api/contracts/{contract}", Body(new { body = "MEMBERSHIP AGREEMENT" })), "edit");
            await Json(await person.PostAsync($"/api/contracts/{contract}/send", null), "send");
            var token = (await Json(await person.PostAsync($"/api/contracts/{contract}/send?resend=true", null), "send again")).GetProperty("signingUrl").GetString()!.Split("/sign/").Last();
            await Json(await anon.PostAsync($"/api/public/contracts/{token}/sign", Body(new { signatureName = "Anna Muster", agreed = true })), "Anna signs");
            (await Json(await person.PostAsync($"/api/contracts/{contract}/countersign", Body(new { signatureName = "A Colleague", agreed = true })), "countersign"))
                .GetProperty("status").GetString().Should().Be("countersigned");
            await Json(await person.PostAsync($"/api/contracts/{contract}/resend-copy", null), "send the copy again");
        }
        (await Json(await person.PostAsync($"/api/contracts/{await DraftAsync(person, new { leadId = lead })}/void", Body(new { reason = "Another one" })), "void"))
            .GetProperty("status").GetString().Should().Be("voided");
        (await Json(await person.PostAsync("/api/contracts/signed-copy", SignedCopy("contractId", await DraftAsync(person, new { dealId = deal }))), "a signed copy"))
            .GetProperty("signedElsewhere").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ALeadWhoseDealTheyMayNotSeeTakesNoContractFromThem()
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var (lead, _, onLead, onDeal) = await WithContractsAsync(team.Owner);

        foreach (var refused in new[]
        {
            await team.Rep.PostAsync("/api/contracts/draft", Body(new { leadId = lead })),
            await team.Rep.PostAsync("/api/contracts/signed-copy", SignedCopy("leadId", lead)),
        })
        {
            refused.StatusCode.Should().Be(HttpStatusCode.NotFound, "it would be as hidden from them as the deal is");
            (await refused.Content.ReadAsStringAsync()).Should().Contain("ContractDeal.NotFound");
        }

        (await Json(await team.Owner.GetAsync($"/api/contracts/for-lead/{lead}"), "the owner's")).EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).Should().BeEquivalentTo([onDeal, onLead]);
        (await Json(await team.Rep.GetAsync($"/api/attachments?entityType=lead&recordId={lead}"), "the lead's files")).GetArrayLength().Should().Be(0, "nothing was kept of what was refused");
    }

    [Fact]
    public async Task TheSignedCopyOfAContractIsAsHiddenAsTheContract_WhereItIsKeptWithTheLead()
    {
        // Signed on paper before there was a deal, the copy is one of the lead's files.
        await using var team = await ClubTeam.OpenAsync();
        var lead = (await Json(await team.Owner.PostAsync("/api/leads", Body(new { name = "Anna Muster", email = "anna@example.ch", status = "New" })), "add a lead")).GetProperty("id").GetGuid();
        await Json(await team.Owner.PostAsync("/api/contracts/signed-copy", SignedCopy("leadId", lead)), "a signed copy for the lead");
        async Task<List<Guid>> FilesOf(HttpClient who)
        {
            var files = (await Json(await who.GetAsync($"/api/attachments?entityType=lead&recordId={lead}"), "the lead's files")).EnumerateArray().Select(f => f.GetProperty("id").GetGuid()).ToList();
            (await who.GetStringAsync($"/api/assistant/look/record/lead/{lead}")).Contains("signed.pdf").Should().Be(files.Count > 0, "Claude names the files the app lists");
            return files;
        }
        var copy = (await FilesOf(team.Rep)).Should().ContainSingle("there is no deal yet").Subject;

        var deal = (await Json(await team.Owner.PostAsync($"/api/leads/{lead}/convert", Body(new { createDeal = true, dealName = "Gold", dealAmount = 50000 })), "the lead becomes a deal"))
            .GetProperty("dealId").GetGuid();
        await Json(await team.Owner.PutAsync($"/api/deals/{deal}", Body(new { isPrivate = true })), "a private one");

        (await FilesOf(team.Rep)).Should().BeEmpty();
        (await team.Rep.DeleteAsync($"/api/attachments/{copy}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await FilesOf(team.Owner)).Should().Equal(copy);
    }

    [Fact]
    public async Task ALeadWhoseDealIsGoneIsHeldBackFromNobody()
    {
        // The deal a lead names may not exist any more: then there is nothing to keep from anybody.
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var (lead, _, onLead, _) = await WithContractsAsync(team.Owner);
        await factory.ChangeAsync(db => db.Leads.Single(l => l.Id == lead).ConvertedToDealId = Guid.NewGuid());

        await Json(await team.Rep.GetAsync($"/api/contracts/{onLead}"), "read the contract that names only the lead");
        await DraftAsync(team.Rep, new { leadId = lead });
        await Json(await team.Rep.PostAsync("/api/contracts/signed-copy", SignedCopy("leadId", lead)), "a signed copy for the lead");
        await Json(await team.Rep.PostAsync($"/api/leads/{lead}/unconvert", null), "undo the conversion");
    }

    [Fact]
    public async Task TheConversionIntoItIsUndoneByWhoeverMaySeeIt()
    {
        // Undone, the deal has no lead any more, and a contract that names only the lead is on no deal.
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var (lead, deal, onLead, _) = await WithContractsAsync(team.Owner);

        var refused = await team.Rep.PostAsync($"/api/leads/{lead}/unconvert", null);
        refused.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Deal.NotFound");
        (await team.Rep.GetAsync($"/api/contracts/{onLead}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await Json(await team.Owner.GetAsync($"/api/leads/{lead}"), "the lead")).GetProperty("convertedToDealId").GetGuid().Should().Be(deal);

        (await Json(await team.Owner.PostAsync($"/api/leads/{lead}/unconvert", null), "the owner undoes it")).GetProperty("isConverted").GetBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData("folded into another lead")]
    [InlineData("deleted")]
    public async Task AContractThatNamesOnlyALeadStaysOnTheDealThatLeadBecame_WhenTheLeadIs(string what)
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        using var db = SqliteDb.Open(connection);
        var now = DateTime.UtcNow;
        var owner = new User { Id = Guid.NewGuid(), Name = "Owner", Email = "owner@example.ch", CreatedAtUtc = now };
        var rep = new User { Id = Guid.NewGuid(), Name = "Rep", Email = "rep@example.ch", CreatedAtUtc = now };
        var org = new Organization { Id = Guid.NewGuid(), Name = "Pavillon46", OwnerUserId = owner.Id, CreatedAtUtc = now };
        Deal DealOf(User whose, bool isPrivate) => new() { Id = Guid.NewGuid(), UserId = whose.Id, OrganizationId = org.Id, Name = "Gold", Value = "1", IsPrivate = isPrivate, CreatedAtUtc = now };
        Lead LeadOf(Deal became) => new()
        {
            Id = Guid.NewGuid(), UserId = owner.Id, OrganizationId = org.Id, Name = "Anna Muster", Email = "anna@example.ch", Status = "Won",
            IsConverted = true, ConvertedToDealId = became.Id, CreatedAtUtc = now,
        };
        var (ours, theirs) = (DealOf(owner, isPrivate: true), DealOf(rep, isPrivate: false));
        var (lead, other) = (LeadOf(ours), LeadOf(theirs));
        var contract = new Contract
        {
            Id = Guid.NewGuid(), OrganizationId = org.Id, LeadId = lead.Id, Title = "Membership", Body = "MEMBERSHIP AGREEMENT", Status = ContractStatuses.Draft,
            CreatedByUserId = owner.Id, CreatedAtUtc = now, UpdatedAtUtc = now,
        };
        db.AddRange(owner, rep, org, ours, theirs, lead, other, contract);
        db.OrganizationMembers.AddRange(
            new OrganizationMember { OrganizationId = org.Id, UserId = owner.Id, Role = OrgMemberRole.Owner, JoinedAtUtc = now },
            new OrganizationMember { OrganizationId = org.Id, UserId = rep.Id, Role = OrgMemberRole.Member, JoinedAtUtc = now });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        using var acting = db.ActFor(org.Id, rep.Id);
        var leads = new LeadRepository(db);

        (what == "deleted" ? await leads.DeleteAsync(lead.Id, rep.Id, org.Id) : await leads.MergeIntoAsync(other.Id, lead.Id, rep.Id, org.Id)).Should().BeTrue();
        db.ChangeTracker.Clear();

        var contracts = new ContractRepository(db);
        (await contracts.GetByIdAsync(contract.Id, rep.Id, org.Id)).Should().BeNull();
        (await contracts.GetByIdAsync(contract.Id, owner.Id, org.Id)).Should().NotBeNull();
        (await contracts.GetForDealAsync(ours.Id, owner.Id, org.Id)).Should().ContainSingle("the deal goes on showing its contract");
        (await contracts.GetForDealAsync(theirs.Id, owner.Id, org.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task ClaudeShowsItsContractsToWhomTheAppShowsThem()
    {
        await using var team = await ClubTeam.OpenAsync();
        var (lead, _, contract, _) = await WithContractsAsync(team.Owner);
        await Json(await team.Owner.PutAsync($"/api/contracts/{contract}", Body(new { title = "Membership of the founder", body = "MEMBERSHIP AGREEMENT" })), "edit");
        await Json(await team.Owner.PostAsync($"/api/contracts/{contract}/send", null), "send");

        foreach (var (who, sees) in new[] { (team.Owner, true), (team.Rep, false) })
        {
            var theLead = await who.GetStringAsync($"/api/assistant/look/record/lead/{lead}");
            var shows = new Dictionary<string, bool>
            {
                ["the app"] = (await who.GetAsync($"/api/contracts/{contract}")).IsSuccessStatusCode,
                ["its record"] = (await who.GetAsync($"/api/assistant/look/record/contract/{contract}")).IsSuccessStatusCode,
                ["the lead's record"] = theLead.Contains("Membership of the founder"),
                // The lead's own tracker says "contract sent" too, to everybody, but not who sent it.
                ["when the lead was last written to"] = theLead.Contains("contract sent, Olga Owner"),
                ["the contracts that are out"] = (await ClubTeam.LookAsync(who, "work", new { what = "contracts_out" })).GetRawText().Contains("Membership of the founder"),
                ["the search"] = (await ClubTeam.LookAsync(who, "search", new { words = new[] { "Membership of the founder" } })).GetProperty("found").GetRawText().Contains("Membership of the founder"),
            };
            shows.Where(s => s.Value != sees).Select(s => s.Key).Should().BeEmpty(sees ? "the owner sees it everywhere" : "a rep who may not see the deal sees it nowhere");
        }
    }

    [Fact]
    public async Task ItsTasksAndActivitiesAreAsHiddenAsTheDeal()
    {
        // They carry the deal's name and what was said, and the rep's Activities,
        // Tasks, Recent Activity and Reports chart all listed them.
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var deal = await DealAsync(team, isPrivate: true, "50000");
        var lead = (await Json(await team.Owner.PostAsync("/api/leads", Body(new { name = "Müller family", email = "mueller@example.ch", status = "New" })), "owner adds a lead"))
            .GetProperty("id").GetGuid();
        var activity = (await Json(await team.Owner.PostAsync("/api/activities", Body(new { type = "call", subject = "Agreed 20% discount", dealId = deal, leadId = lead })), "owner logs a call"))
            .GetProperty("id").GetGuid();
        var task = (await Json(await team.Owner.PostAsync("/api/tasks", Body(new { title = "Send the Müller offer", dealId = deal })), "owner adds a task"))
            .GetProperty("id").GetGuid();

        (await Json(await team.Rep.GetAsync($"/api/activities/deal/{deal}"), "rep's deal activities")).GetArrayLength().Should().Be(0);
        (await Json(await team.Rep.GetAsync($"/api/activities/lead/{lead}"), "rep's lead activities")).GetArrayLength().Should().Be(0);
        (await Json(await team.Rep.GetAsync($"/api/tasks/by-deal/{deal}"), "rep's deal tasks")).GetArrayLength().Should().Be(0);
        foreach (var list in new[] { "/api/activities", "/api/activities/all", "/api/tasks", "/api/tasks/all", "/api/search?q=offer", "/api/search?q=discount" })
        {
            var body = await (await team.Rep.GetAsync(list)).Content.ReadAsStringAsync();
            body.Should().NotContain("Agreed 20% discount", list).And.NotContain("Send the Müller offer", list).And.NotContain("Secret", list);
        }
        (await team.Rep.GetAsync($"/api/tasks/{task}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await team.Rep.GetAsync($"/api/tasks/{task}/comments")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await team.Rep.PutAsync($"/api/tasks/{task}", Body(new { title = "Mine now" }))).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await team.Rep.DeleteAsync($"/api/activities/{activity}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await Json(await team.Owner.GetAsync($"/api/activities/deal/{deal}"), "owner's deal activities")).GetArrayLength().Should().Be(1);
        (await Json(await team.Owner.GetAsync($"/api/tasks/by-deal/{deal}"), "owner's deal tasks")).GetArrayLength().Should().Be(1);
        (await Json(await team.Owner.GetAsync($"/api/tasks/{task}"), "owner's task")).GetProperty("dealName").GetString().Should().Be("Secret");
    }

    [Fact]
    public async Task TheTaskAndActivityFilterRunsOnARealDatabase()
    {
        // The in-memory provider runs the deal-visibility filter in memory. This runs it
        // as SQL, in the shapes the repositories use: paged, counted, grouped.
        using var connection = new SqliteConnection("DataSource=:memory:");
        using var db = SqliteDb.Open(connection);
        var now = DateTime.UtcNow;
        var owner = new User { Id = Guid.NewGuid(), Name = "Owner", Email = "owner@example.ch", CreatedAtUtc = now };
        var rep = new User { Id = Guid.NewGuid(), Name = "Rep", Email = "rep@example.ch", CreatedAtUtc = now };
        var org = new Organization { Id = Guid.NewGuid(), Name = "Pavillon46", OwnerUserId = owner.Id, CreatedAtUtc = now };
        db.AddRange(owner, rep, org);
        db.OrganizationMembers.AddRange(
            new OrganizationMember { OrganizationId = org.Id, UserId = owner.Id, Role = OrgMemberRole.Owner, JoinedAtUtc = now },
            new OrganizationMember { OrganizationId = org.Id, UserId = rep.Id, Role = OrgMemberRole.Member, JoinedAtUtc = now });
        var secret = new Deal { Id = Guid.NewGuid(), UserId = owner.Id, OrganizationId = org.Id, Name = "Secret", Value = "1", IsPrivate = true, CreatedAtUtc = now };
        var open = new Deal { Id = Guid.NewGuid(), UserId = owner.Id, OrganizationId = org.Id, Name = "Open", Value = "1", CreatedAtUtc = now };
        var lead = new Lead { Id = Guid.NewGuid(), UserId = owner.Id, OrganizationId = org.Id, Name = "Lead", Email = "lead@example.ch", Status = "New", CreatedAtUtc = now };
        db.AddRange(secret, open, lead);
        // On the private deal, on the open one, on the lead alone, and on the lead since the private deal it was on was deleted.
        foreach (var (dealId, isPrivate) in new (Guid?, bool)[] { (secret.Id, false), (open.Id, false), (null, false), (null, true) })
        {
            db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), UserId = owner.Id, OrganizationId = org.Id, Title = "Task", LeadId = lead.Id, DealId = dealId, IsPrivate = isPrivate, CreatedAtUtc = now });
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = owner.Id, OrganizationId = org.Id, Type = "call", LeadId = lead.Id, DealId = dealId, IsPrivate = isPrivate, CreatedAtUtc = now });
        }
        // An activity on no record is what a deleted record left behind.
        db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = owner.Id, OrganizationId = org.Id, Type = "call", CreatedAtUtc = now });
        await db.SaveChangesAsync();
        // As the requests do: they read as the organization.
        using var acting = db.ActFor(org.Id, rep.Id);
        var tasks = new TaskRepository(db);
        var activities = new ActivityRepository(db);

        (await tasks.GetPagedAsync(rep.Id, org.Id, 0, 50)).TotalCount.Should().Be(2);
        (await tasks.GetPagedAsync(owner.Id, org.Id, 0, 50)).TotalCount.Should().Be(4);
        (await tasks.GetByDealIdAsync(secret.Id, rep.Id, org.Id)).Should().BeEmpty();
        (await tasks.GetCountByStatusAsync(rep.Id, org.Id, Domain.Enums.TaskStatus.Todo)).Should().Be(2);
        (await activities.GetPagedAsync(rep.Id, org.Id, 0, 50)).TotalCount.Should().Be(2);
        (await activities.GetPagedAsync(owner.Id, org.Id, 0, 50)).TotalCount.Should().Be(5);
        (await activities.GetActivityCountsByOrgAsync(rep.Id, org.Id))[owner.Id].Should().Be(2);
        (await activities.GetLastActivityByDealIdsAsync(rep.Id, org.Id, new[] { secret.Id, open.Id })).Keys.Should().Equal(open.Id);
    }

    [Fact]
    public async Task OnlyTheCreatorOwnerOrAManagerMakesADealPrivate()
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        var deal = await DealAsync(team, isPrivate: false, "1000");

        var refused = await team.Rep.PutAsync($"/api/deals/{deal}", Body(new { isPrivate = true }));
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, "a rep could otherwise hide a colleague's deal from the team");
        (await Json(await team.Rep.PutAsync($"/api/deals/{deal}", Body(new { description = "Called them" })), "other edits still work"))
            .GetProperty("isPrivate").GetBoolean().Should().BeFalse();
        (await Json(await team.Owner.PutAsync($"/api/deals/{deal}", Body(new { isPrivate = true })), "the owner can"))
            .GetProperty("isPrivate").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task SavedForecastsAreAManagers()
    {
        using var factory = new CustomWebApplicationFactory();
        var team = await TeamAsync(factory);
        await DealAsync(team, isPrivate: true, "50000", closes: WorkspaceToday);

        (await team.Rep.PostAsync("/api/reporting/forecast-snapshot", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var saved = await Json(await team.Owner.PostAsync("/api/reporting/forecast-snapshot", null), "owner saves");
        saved.GetProperty("rows")[0].GetProperty("openValue").GetDecimal().Should().Be(50000);
        (await team.Rep.GetAsync("/api/reporting/forecast-snapshots")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var refused = await team.Rep.GetAsync("/api/reporting/forecast-snapshot");
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the saved rows carry the private deal's amount and owner");
        (await refused.Content.ReadAsStringAsync()).Should().Contain("Your role here does not let you see saved forecasts.");
    }

    [Fact]
    public async Task PersonalForecastsAreEachPersonsOwn()
    {
        // With no organization, "OrganizationId IS NULL" was everyone's: saving one
        // person's forecast deleted every other personal user's for the month.
        using var factory = new CustomWebApplicationFactory();
        var (first, firstId) = await SignInAsync(factory, "first@example.ch");
        var (second, secondId) = await SignInAsync(factory, "second@example.ch");
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var today = WorkspaceToday;
            db.Deals.Add(new Deal { Id = Guid.NewGuid(), UserId = firstId, Name = "Mine", Value = "700", Currency = "CHF", Probability = 50, ExpectedCloseDateUtc = today, CreatedAtUtc = DateTime.UtcNow });
            db.Deals.Add(new Deal { Id = Guid.NewGuid(), UserId = secondId, Name = "Theirs", Value = "300", Currency = "CHF", Probability = 50, ExpectedCloseDateUtc = today, CreatedAtUtc = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        await Json(await first.PostAsync("/api/reporting/forecast-snapshot", null), "first saves");
        await Json(await second.PostAsync("/api/reporting/forecast-snapshot", null), "second saves");

        var firsts = await Json(await first.GetAsync("/api/reporting/forecast-snapshot"), "first reads");
        firsts.GetArrayLength().Should().Be(1);
        firsts[0].GetProperty("openValue").GetDecimal().Should().Be(700);
        var seconds = await Json(await second.GetAsync("/api/reporting/forecast-snapshot"), "second reads");
        seconds.GetArrayLength().Should().Be(1);
        seconds[0].GetProperty("openValue").GetDecimal().Should().Be(300);
    }
}
