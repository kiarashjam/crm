using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.ClubTeam;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>The leads as Claude looks through them: who waits, who was lost and why, where they came from.</summary>
public class AssistantLeadsTests
{
    private static readonly DateTime Now = DateTime.UtcNow;

    private static string Day(int days) => RegionalSettings.TodayIn(RegionalSettings.ZoneOf(null), Now.AddDays(days)).ToString("yyyy-MM-dd");

    /// <summary>Leads at every point: waiting, being worked, lost in two ways, turned down, and one who became a customer.</summary>
    private static Task SeedAsync(ClubTeam team) => team.App.ChangeAsync(db =>
    {
        foreach (var (name, order) in new[] { ("New", 1), ("Contacted", 2), ("Contract Pending", 3), ("Lost / Not Interested", 4) })
            db.LeadStatuses.Add(new LeadStatus { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = name, DisplayOrder = order });
        db.LeadSources.Add(new LeadSource { Id = Guid.NewGuid(), OrganizationId = team.Org, Name = "Fair", DisplayOrder = 1 });
        var bank = new Company { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Crédit Alpin", CreatedAtUtc = Now };
        var (vip, golf) = (Tag("VIP"), Tag("Golf"));
        db.AddRange(bank, vip, golf);

        // Nobody has answered these two.
        Lead("Waits longest", "New", 9, l => { l.FirstResponseDueAtUtc = Now.AddDays(-8); l.Source = "Website"; l.City = "Genève"; l.LeadScore = 10; });
        Lead("Waits too", "New", 2, l => { l.FirstResponseDueAtUtc = Now.AddDays(1); l.Source = "Website"; l.AssignedToUserId = team.RepId; l.City = "Zürich"; Wears(l, vip); });
        // An imported one has no clock, so nobody is waiting for an answer.
        Lead("Imported", "New", 30, l => l.City = " ");
        Lead("Called twice", "Contacted", 20, l => { l.FirstResponseAtUtc = Now.AddDays(-19); l.FirstResponseDueAtUtc = Now.AddDays(-19); l.LastContactedAt = Now.AddDays(-5); l.CompanyId = bank.Id;
            l.AssignedToUserId = team.RepId; l.PipelineState = """{"outreachStatus":"contacted","contactOutcome":"follow_up"}"""; l.LeadScore = 80; Wears(l, vip); Wears(l, golf); });
        Lead("Said yes", "Contract Pending", 40, l => { l.LastContactedAt = Now.AddDays(-1); l.Source = "Referral"; l.ContactPersonName = "Ueli Örtli";
            l.PipelineState = """{"outreachStatus":"contacted","contactOutcome":"meeting_scheduled","meetingDate":"2026-01-10","meetingAttended":true,"stillInterested":true}"""; });
        Lead("Too expensive", "Contacted", 50, l => l.PipelineState = """{"stillInterested":false,"dropoutReason":"not_within_budget"}""");
        Lead("Turned down", "Lost / Not Interested", 60, l => l.PipelineState = """{"contractStatus":"profile_rejected","rejectionReason":"other","rejectionReasonOther":"Two members were against it"}""");
        Lead("Lost by a click", "Lost / Not Interested", 70, l => l.AssignedToUserId = team.OwnerId);
        Lead("Is a member now", "Signed", 80, l => { l.IsConverted = true; l.ConvertedAtUtc = Now.AddDays(-3); l.Source = "website"; });

        Tag Tag(string name) => new() { Id = Guid.NewGuid(), OrganizationId = team.Org, OwnerUserId = team.OwnerId, Name = name, CreatedAtUtc = Now, UpdatedAtUtc = Now };
        void Wears(Lead lead, Tag tag) => db.RecordTags.Add(new RecordTag
        {
            Id = Guid.NewGuid(), OrganizationId = team.Org, OwnerUserId = team.OwnerId, TagId = tag.Id, EntityType = RecordTypes.Lead, RecordId = lead.Id, CreatedAtUtc = Now,
        });
        void Lead(string name, string status, int daysAgo, Action<Lead> more)
        {
            var lead = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Status = status, CreatedAtUtc = Now.AddDays(-daysAgo) };
            more(lead);
            db.Leads.Add(lead);
        }
    });

    private static IEnumerable<string> Names(JsonElement answer) => answer.GetProperty("items").EnumerateArray().Select(d => d.GetProperty("name").GetString()!);

    private static Dictionary<string, int> Groups(JsonElement answer) =>
        answer.GetProperty("groups").EnumerateArray().ToDictionary(g => g.GetProperty("key").GetString()!, g => g.GetProperty("count").GetInt32());

    /// <summary>On both hosts: every filter alone, and what it has to leave.</summary>
    private static async Task FiltersAsync(ClubTeam team)
    {
        await SeedAsync(team);
        async Task Leaves(object question, params string[] leads) =>
            Names(await LookAsync(team.Reader, "leads", question)).Should().BeEquivalentTo(leads, JsonSerializer.Serialize(question, Json));

        await Leaves(new { }, "Waits longest", "Waits too", "Imported", "Called twice", "Said yes");
        await Leaves(new { state = "lost" }, "Too expensive", "Turned down", "Lost by a click");
        await Leaves(new { state = "converted" }, "Is a member now");
        await Leaves(new { waitingOnly = true }, "Waits longest", "Waits too");
        await Leaves(new { words = "credit twice" }, "Called twice");
        await Leaves(new { words = "ortli" }, "Said yes");
        await Leaves(new { words = "geneve" }, "Waits longest");
        await Leaves(new { statuses = new[] { "lost / not interested", "SIGNED" } }, "Turned down", "Lost by a click", "Is a member now");
        await Leaves(new { sources = new[] { "website" } }, "Waits longest", "Waits too");
        await Leaves(new { sources = new[] { "Fair" } });
        await Leaves(new { steps = new[] { "outreach" } }, "Waits longest", "Waits too", "Imported", "Called twice");
        await Leaves(new { steps = new[] { "Contract" }, state = "all" }, "Said yes", "Turned down");
        await Leaves(new { owner = "nobody" }, "Waits longest", "Imported", "Said yes");
        await Leaves(new { owner = team.RepId }, "Waits too", "Called twice");
        await Leaves(new { from = Day(-60), to = Day(-50) }, "Too expensive", "Turned down");
        await Leaves(new { quietSince = Day(-4) }, "Waits longest", "Imported", "Called twice");
        await Leaves(new { lossReason = "fee" }, "Too expensive");
        await Leaves(new { lossReason = "two members were against it" }, "Turned down");
        await Leaves(new { lossReason = "No reason given" }, "Lost by a click");
        await Leaves(new { town = "geneve" }, "Waits longest");
        await Leaves(new { tag = "vip" }, "Waits too", "Called twice");
        Names(await LookAsync(team.Rep, "leads", new { owner = "me" })).Should().BeEquivalentTo("Waits too", "Called twice");

        Names(await LookAsync(team.Rep, "leads", new { waitingOnly = true })).Should().Equal(["Waits longest", "Waits too"], "who waits longest comes first");
        Names(await LookAsync(team.Rep, "leads", new { sort = "last_contact" })).Should().Equal("Imported", "Waits longest", "Waits too", "Called twice", "Said yes");
        Names(await LookAsync(team.Rep, "leads", new { sort = "score", take = 2 })).Should().Equal("Called twice", "Waits longest");
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "tag" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["VIP"] = 2, ["Golf"] = 1, ["No tag"] = 3 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "source", state = "all" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["Website"] = 3, ["Referral"] = 1, ["No source"] = 5 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "loss_reason" })).Should().BeEquivalentTo(
            new Dictionary<string, int> { ["Membership Fee Considered Too High"] = 1, ["Two members were against it"] = 1, ["No reason given"] = 1 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "step" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["Outreach"] = 4, ["Contract"] = 1 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "town" })).Should().BeEquivalentTo(new Dictionary<string, int> { ["Genève"] = 1, ["Zürich"] = 1, ["No town"] = 3 });
        Groups(await LookAsync(team.Rep, "leads", new { groupBy = "month" })).Values.Sum().Should().Be(9, "all who came, whatever became of them");
    }

    [Fact]
    public async Task EachFilterLeavesWhatItSays()
    {
        await using var team = await OpenAsync();
        await FiltersAsync(team);
    }

    [SqlServerFact]
    public Task EachFilterLeavesWhatItSays_OnSqlServer() => OnSqlServerAsync(FiltersAsync);

    [Fact]
    public async Task ALeadSaysWhereItIs_AndWhatToDoNext()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        var claude = await team.App.ClaudeAsync(team.Rep, team.Org);

        var called = (await LookAsync(claude, "leads", new { words = "called twice" })).GetProperty("items")[0];
        called.GetProperty("nextStep").GetString().Should().Be("Book the meeting. They asked for a follow-up.");
        called.GetProperty("company").GetString().Should().Be("Crédit Alpin");
        called.GetProperty("owner").GetString().Should().Be("René Rep");
        called.GetProperty("lastContact").GetString().Should().Be(Day(-5));
        called.GetProperty("waitingDays").ValueKind.Should().Be(JsonValueKind.Null, "somebody answered it");

        var waits = (await LookAsync(claude, "leads", new { words = "waits longest" })).GetProperty("items")[0];
        waits.GetProperty("waitingDays").GetInt32().Should().Be(9);
        waits.GetProperty("nextStep").GetString().Should().StartWith("Make the first call");

        var refused = (await LookAsync(claude, "leads", new { state = "lost", words = "turned down" })).GetProperty("items")[0];
        refused.GetProperty("step").GetString().Should().Be("Contract", "where it was lost");
        refused.GetProperty("lossReason").GetString().Should().Be("Two members were against it");
        refused.GetProperty("nextStep").ValueKind.Should().Be(JsonValueKind.Null);
        (await LookAsync(claude, "leads", new { state = "lost", words = "too expensive" })).GetProperty("items")[0]
            .GetProperty("status").GetString().Should().Be("Contacted", "the tracker says it is lost, whatever the status still says");
        (await LookAsync(claude, "leads", new { state = "lost", words = "by a click" })).GetProperty("items")[0]
            .GetProperty("nextStep").ValueKind.Should().Be(JsonValueKind.Null, "its tracker is empty, but nobody has to call somebody who is lost");
    }

    [Fact]
    public async Task WhoAskedNotToBeContactedIsMarked_HoweverTheClubKnowsThem()
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);
        await team.App.ChangeAsync(db =>
        {
            Lead Named(string name) => db.Leads.Single(l => l.Name == name);
            Stopped("Made from the lead", team.Org, c => c.ConvertedFromLeadId = Named("Called twice").Id);
            Stopped("With the same address", team.Org, c => c.Email = $" {Named("Imported").Email.ToUpperInvariant()}");
            Stopped("Of another workspace", Guid.NewGuid(), c => c.Email = Named("Said yes").Email);

            void Stopped(string name, Guid workspace, Action<Contact> how)
            {
                var contact = new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = workspace, Name = name, Email = "stopped@example.com", DoNotContact = true, CreatedAtUtc = Now };
                how(contact);
                db.Contacts.Add(contact);
            }
        });

        var claude = await team.App.ClaudeAsync(team.Rep, team.Org);
        Marked(await LookAsync(claude, "leads", new { })).Should().BeEquivalentTo("Called twice", "Imported");
        Marked(await LookAsync(claude, "work", new { what = "next_steps", who = "team" })).Should().BeEquivalentTo("Called twice", "Imported");

        static IEnumerable<string> Marked(JsonElement answer) =>
            answer.GetProperty("items").EnumerateArray().Where(l => l.GetProperty("doNotContact").GetBoolean()).Select(l => l.GetProperty("name").GetString()!);
    }

    [Theory]
    [InlineData("""{"statuses":["New","Hot"]}""", "There is no status \"Hot\". Choose one of: New, Contacted, Contract Pending, Lost / Not Interested, Signed.")]
    [InlineData("""{"sources":["Radio"]}""", "There is no source \"Radio\". Choose one of: Fair, ")]
    [InlineData("""{"steps":["Negotiation"]}""", "There is no step \"Negotiation\". Choose one of: Outreach, Meeting, Contract, Signature, Deposit, No step.")]
    [InlineData("""{"town":"Bern"}""", "There is no town \"Bern\". Choose one of: ")]
    [InlineData("""{"tag":"Tennis"}""", "There is no tag \"Tennis\". Choose one of: Golf, VIP.")]
    [InlineData("""{"lossReason":"weather"}""", "There is no reason \"weather\". Choose one of: ")]
    [InlineData("""{"state":"won"}""", "There is no state \"won\". Choose one of: open, lost, converted, all.")]
    public async Task AWordNobodyKnowsIsRefused_NotAnsweredWithNothing(string question, string words)
    {
        await using var team = await OpenAsync();
        await SeedAsync(team);

        (await RefusedAsync(team.Rep, "leads", JsonDocument.Parse(question).RootElement)).Should().StartWith(words);
    }

    [Fact]
    public async Task ThePagesHoldEveryLeadOnce_EvenWhenAllCameInTheSameMoment()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db => db.Leads.AddRange(Enumerable.Range(1, 45).Select(n => new Lead
        {
            Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = $"Lead {n % 5}", Email = $"lead{n}@example.com", Status = "New", CreatedAtUtc = Now, LeadScore = n % 3,
        })));

        foreach (var sort in new[] { "newest", "oldest", "waiting_longest", "score", "name", "last_contact" })
        {
            var seen = new List<string>();
            for (var page = 1; page <= 4; page++)
                seen.AddRange((await LookAsync(team.Rep, "leads", new { sort, page, take = 15 })).GetProperty("items").EnumerateArray().Select(l => l.GetProperty("id").GetString()!));
            seen.Should().HaveCount(45, sort).And.OnlyHaveUniqueItems(sort);
        }
    }
}
