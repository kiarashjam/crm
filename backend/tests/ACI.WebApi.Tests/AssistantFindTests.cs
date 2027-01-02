using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.FindWorld;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.WebApi.Tests;

/// <summary>
/// What Claude looks up to find a record, open it and name things as the workspace does
/// (AssistantFindController): each person what they see in the app, and nobody what is closed to
/// Claude. Every record is read through FindWorld.ReadAsync, which looks for that in the whole answer.
/// </summary>
public class AssistantFindTests
{
    private static List<(string Kind, string Title)> Related(JsonElement record) =>
        record.GetProperty("related").EnumerateArray().Select(r => (r.GetProperty("kind").GetString()!, r.GetProperty("title").GetString()!)).ToList();

    private static List<string?> History(JsonElement record, string field = "text") =>
        record.GetProperty("history").EnumerateArray().Select(h => h.GetProperty(field).ToString()).ToList()!;

    private static string? Fact(JsonElement record, string name) =>
        record.GetProperty("facts").TryGetProperty(name, out var fact) ? fact.ToString() : null;

    private static string Day(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById("Europe/Zurich")).ToString("yyyy-MM-dd");

    // ── one record ─────────────────────────────────────────────────────────

    [Fact]
    public async Task EveryKindOpens_ForSomeoneWhoMayOnlyLook_AndForClaude()
    {
        await using var world = await OpenAsync();
        await world.Olivia.Client.LetClaudeInAsync(world.Club);
        var claude = await world.App.ClaudeAsync(world.Vera.Client, world.Club);

        foreach (var kind in LookKinds.All)
            foreach (var client in new[] { world.Vera.Client, claude })
            {
                var record = await world.RecordAsync(client, kind);
                record.GetProperty("kind").GetString().Should().Be(kind);
                record.GetProperty("id").GetGuid().Should().Be(world.Ids[kind]);
                record.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace(kind);
            }
    }

    [Fact]
    public async Task ALeadSaysWhereItStandsAndWhatHappened()
    {
        await using var world = await OpenAsync((w, db) => db.Activities.Add(new Activity
        {
            Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, LeadId = w.Ids["lead"], Type = "system", OccurredAtUtc = Now.AddDays(-69),
            Subject = "Status auto-updated to Connected", Body = "They came to the meeting.\n[auto-status rule=meeting_held phase=2]",
        }));

        var lead = await world.RecordAsync(world.Anna.Client, "lead");

        lead.GetProperty("state").GetString().Should().Be("Connected");
        lead.GetProperty("version").GetGuid().Should().NotBeEmpty("a change sends it back");
        lead.GetProperty("phones").EnumerateArray().Single().GetString().Should().Be("+41 79 302 78 63");
        lead.GetProperty("strangers").GetProperty("message").GetString().Should().Be("Is there a berth for our boat?", "they typed it, so it must not pass for the team's words");
        lead.GetProperty("facts").GetProperty("tracker").EnumerateArray().Select(t => t.GetString())
            .Should().Equal("Outreach: Contacted (2026-11-02), Meeting scheduled (2026-11-09)", "Meeting: They came");
        (Fact(lead, "step"), Fact(lead, "nextStep")).Should().Be(("Meeting", "Ask them to sign the contract."), "it is out already, whatever nobody put on the tracker");
        Fact(lead, "owner").Should().Be("Anna Meier");
        Fact(lead, "contract").Should().Be($"has had our contract since {Day(Now.AddDays(-8))} (8 days) and has not signed");
        Fact(lead, "emailSequence").Should().Be($"Welcome, step 2 of 3, next on {Day(Now.AddDays(3))}");
        Fact(lead, "tags").Should().Contain("Sailor");
        Fact(lead, "ownFields").Should().Contain("Sailing, Wine");
        Related(lead).Should().BeEquivalentTo([
            ("contact", "Käthi Keller"), ("company", "Garage Perret SA"), ("contract", "Membership agreement"), ("meeting", "Meeting"), ("task", "Send the offer")]);
        History(lead).Should().Equal("meeting. Coffee, and a walk through the harbour.", "email. Please call me in the morning.", "note. Asked about the boat dock.",
            "Status auto-updated to Connected. They came to the meeting.", "New → Connected", "New");
        History(lead, "who").Should().Equal("", "", "Ben Favre", "Anna Meier", "Ben Favre", "Anna Meier");
        History(lead, "fromOutside").Should().Equal("True", "True", "False", "False", "False", "False");
    }

    [Fact]
    public async Task ACompanySaysWithWhomEachEntryWas()
    {
        await using var world = await OpenAsync();

        var company = await world.RecordAsync(world.Anna.Client, "company");

        company.GetProperty("history").EnumerateArray().Select(h => string.Join(" + ", h.GetProperty("on").EnumerateArray().Select(o => o.GetProperty("name").GetString())))
            .Should().Equal("Käthi Keller", "Käthi Keller", "Company membership + Käthi Keller", "Käthi Keller");
        History(await world.RecordAsync(world.Anna.Client, "deal"), "on").Should().Equal("");
    }

    [Fact]
    public async Task WhenSomebodyWasLastSpokenWithIsTheSameOnAllTheirRecords_AndInTheSearch()
    {
        // Ben wrote to her yesterday about his private deal, which only he and who sees every deal may know. One meeting was only asked for, and another is next week.
        await using var world = await OpenAsync((w, db) =>
        {
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = w.Ben.Id, OrganizationId = w.Club, Type = "email", Direction = "outbound", ContactId = w.Ids["contact"], DealId = w.Hidden["deal"], OccurredAtUtc = Now.AddDays(-1), CreatedAtUtc = Now });
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Type = "meeting", LeadId = w.Ids["lead"], OccurredAtUtc = Now.AddDays(7), CreatedAtUtc = Now });
            db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = "Zara Dupont", Email = "zara@example.com", Status = "Contacted", CreatedAtUtc = Now });
        });

        // Ben called about her deal, which is a call with her; what she wrote herself is told apart, and so is a note. What stands over it is only on the record.
        var (yesterday, call) = ($"{Day(Now.AddDays(-1))}, e-mail, Ben Favre; last note on {Day(Now.AddDays(-1))}, Ben Favre", $"{Day(Now.AddDays(-6))}, call, Ben Favre; they wrote on {Day(Now.AddDays(-3))}");
        foreach (var (client, last, more) in new[] { (world.Ben.Client, yesterday, ": \"note\", which may tell of a call or a visit"), (world.Anna.Client, call, null) })
        {
            foreach (var kind in new[] { "lead", "contact", "company", "deal" })
                Fact(await world.RecordAsync(client, kind), "lastContact").Should().Be(last + more, kind);
            var found = (await AskAsync(client, "search", new { words = new[] { "Käthi Keller", "Company membership", "Zara Dupont" }, kinds = new[] { "lead", "contact", "deal" } })).GetProperty("found")
                .EnumerateArray().ToDictionary(f => f.GetProperty("title").GetString()!, f => f.GetProperty("detail").GetString());
            found["Käthi Keller"].Should().EndWith($", last contact: {last}");
            found["Company membership"].Should().EndWith($", last contact: {last}");
            found["Zara Dupont"].Should().Be("Contacted, nobody has taken it, last contact: no call, meeting or e-mail written down", "that is what the status alone hides");
        }
    }

    [Fact]
    public async Task ADealAmongWhatWasFoundSaysHowMuchAndWhere_AndAnOpenTaskOfTheirsThatItIsLate()
    {
        await using var world = await OpenAsync((w, db) => db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), UserId = w.Ben.Id, OrganizationId = w.Club, AssigneeId = w.Ben.Id, Title = $"Ask about the {Private}", DueDateUtc = Now.AddDays(-2), DealId = w.Hidden["deal"], ContactId = w.Ids["contact"], CreatedAtUtc = Now }));

        var found = (await AskAsync(world.Anna.Client, "search", new { words = new[] { "Käthi Keller", "Company membership" }, kinds = new[] { "lead", "deal" } })).GetProperty("found")
            .EnumerateArray().ToDictionary(f => f.GetProperty("title").GetString()!, f => f.GetProperty("detail").GetString()!);

        found["Company membership"].Should().StartWith("Garage Perret SA, Käthi Keller, CHF 12,500, Talks, last contact: ");
        found["Käthi Keller"].Should().Contain($", task \"Send the offer\" late since {Day(Now.AddDays(-2))}, last contact: ").And.NotContain(Private);
    }

    [Fact]
    public async Task AHitSaysWhoseItIs_WhereTheyAre_AtWhatHour_AndHowTheContractStands()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            // One has a town of her own, the other is where his company is, and of the third nobody knows it.
            db.Leads.AddRange(
                LeadOf(w, "Zara Hirt", l => (l.City, l.CompanyId, l.AssignedToUserId) = ("Lausanne", w.Ids["company"], w.Ben.Id)),
                LeadOf(w, "Yann Hirt", l => l.CompanyId = w.Ids["company"]),
                LeadOf(w, "Xenia Hirt"));
            db.Contacts.Add(new Contact { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = "Walter Hirt", Email = "walter@example.com", CompanyId = w.Ids["company"], CreatedAtUtc = Now });
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Type = "meeting", Subject = "Hirt visits", ContactId = w.Ids["contact"], OccurredAtUtc = LookWorld.Day(3, 13.5), CreatedAtUtc = Now });
            TaskItem TaskOf(string title, Guid? to, TaskStatus status = TaskStatus.Todo) => new() { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Title = title, AssigneeId = to, Status = status, Completed = status == TaskStatus.Completed, CreatedAtUtc = Now };
            db.TaskItems.AddRange(TaskOf("Hirt one", w.Ben.Id), TaskOf("Hirt two", null), TaskOf("Hirt three", w.Ben.Id, TaskStatus.Completed), TaskOf("Hirt four", w.Ben.Id, TaskStatus.Cancelled));
            Contract ContractOf(string title, string status, Action<Contract>? more = null)
            {
                var contract = new Contract { Id = Guid.NewGuid(), OrganizationId = w.Club, Title = title, CounterpartyName = "Zara Hirt", CounterpartyEmail = "zara@example.com", Status = status, Body = Secret, CreatedByUserId = w.Anna.Id, CreatedAtUtc = Now.AddDays(-9), SentAtUtc = status == ContractStatuses.Draft ? null : Now.AddDays(-8), UpdatedAtUtc = Now.AddDays(-2) };
                more?.Invoke(contract);
                return contract;
            }
            db.Contracts.AddRange(ContractOf("Hirt draft", ContractStatuses.Draft), ContractOf("Hirt sent", ContractStatuses.Sent), ContractOf("Hirt declined", ContractStatuses.Declined), ContractOf("Hirt signed", ContractStatuses.SignedByClient, c => c.ClientSignedAtUtc = Now.AddDays(-4)));
        });

        async Task<Dictionary<string, string?>> LinesAsync(params string[] kinds) => (await AskAsync(world.Anna.Client, "search", new { words = new[] { "Hirt" }, kinds })).GetProperty("found")
            .EnumerateArray().ToDictionary(f => f.GetProperty("title").GetString()!, f => f.GetProperty("detail").GetString());

        const string never = "last contact: no call, meeting or e-mail written down";
        (await LinesAsync("lead", "contact")).Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["Zara Hirt"] = $"Garage Perret SA, Lausanne, New, with Ben Favre, {never}", ["Yann Hirt"] = $"Garage Perret SA, Vevey, New, nobody has taken it, {never}",
            ["Xenia Hirt"] = $"New, nobody has taken it, {never}", ["Walter Hirt"] = $"Garage Perret SA, Vevey, {never}",
        });
        (await LinesAsync("meeting", "task", "contract")).Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["Hirt visits"] = "Käthi Keller, at 13:30, by Anna Meier", ["Hirt one"] = "without a day, given to Ben Favre", ["Hirt two"] = "without a day, given to nobody", ["Hirt three"] = "done", ["Hirt four"] = "cancelled",
            ["Hirt draft"] = "Zara Hirt, draft", ["Hirt sent"] = $"Zara Hirt, sent on {Day(Now.AddDays(-8))}", ["Hirt declined"] = $"Zara Hirt, declined on {Day(Now.AddDays(-2))} (sent on {Day(Now.AddDays(-8))})",
            ["Hirt signed"] = $"Zara Hirt, signed by client on {Day(Now.AddDays(-4))} (sent on {Day(Now.AddDays(-8))})",
        });
        // What a line says of the town finds them too.
        Named(await AskAsync(world.Anna.Client, "search", new { words = new[] { "Hirt Vevey" }, kinds = new[] { "lead", "contact" } }), "found").Select(f => f.Kind).Should().BeEquivalentTo(["lead", "contact"]);
    }

    /// <summary>An answer was promised, and only the refusal at the end said that nobody can give one here.</summary>
    [Fact]
    public async Task ARequestForAMeetingSaysWhenNobodyCanAnswerItHere()
    {
        await using var world = await OpenAsync();
        async Task<(string? Line, string? Who)> SaidAsync() => (
            (await AskAsync(world.Anna.Client, "search", new { words = new[] { "harbour" }, kinds = new[] { "meeting" } })).GetProperty("found")[0].GetProperty("detail").GetString(),
            Fact(await world.RecordAsync(world.Anna.Client, "meeting"), "whoCanAnswer"));

        var (line, who) = await SaidAsync();
        line.Should().EndWith(", from them, can only be answered on the website");
        who.Should().StartWith("nobody in CadenceE").And.EndWith("an administrator of the website can");

        await world.App.ChangeAsync(db => db.OnboardingSettings.Add(new OnboardingSettings { Id = Guid.NewGuid(), OrganizationId = world.Club, WebhookUrl = "https://club.example/hook", WebhookSecret = Secret, UpdatedAtUtc = Now }));
        (line, who) = await SaidAsync();
        (line!.EndsWith(", from them"), who).Should().Be((true, null));
    }

    private static Lead LeadOf(FindWorld world, string name, Action<Lead>? more = null)
    {
        var lead = new Lead { Id = Guid.NewGuid(), UserId = world.Anna.Id, OrganizationId = world.Club, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Status = "New", CreatedAtUtc = Now };
        more?.Invoke(lead);
        return lead;
    }

    [Fact]
    public async Task ADealSaysWhatComesNext_AndWhichCompanyItsContactIsOf()
    {
        await using var world = await OpenAsync((w, db) => db.Deals.Single(d => d.Id == w.Ids["deal"]).CompanyId = null);

        var deal = await world.RecordAsync(world.Anna.Client, "deal");

        (Fact(deal, "stage"), Fact(deal, "nextStage"), Fact(deal, "contactsCompany")).Should().Be(("Talks", "Won", "Garage Perret SA"));
        await world.App.ChangeAsync(db => db.Deals.Single(d => d.Id == world.Ids["deal"]).IsWon = false);
        Fact(await world.RecordAsync(world.Anna.Client, "deal"), "nextStage").Should().BeNull("a deal that is lost goes nowhere");
    }

    [Fact]
    public async Task AContractThatIsOverSaysSince_AndThatAReasonIsWritten_NeverWhich()
    {
        await using var world = await OpenAsync();
        async Task<(string?, string?, string?)> OverAsync(string status, string? reason)
        {
            await world.App.ChangeAsync(db =>
            {
                var contract = db.Contracts.Single(c => c.Id == world.Ids["contract"]);
                (contract.Status, contract.ClosedReason, contract.UpdatedAtUtc) = (status, reason, Now.AddDays(-5));
            });
            var record = await world.RecordAsync(world.Vera.Client, "contract");
            return (Fact(record, "declinedOn"), Fact(record, "voidedOn"), Fact(record, "reasonWritten"));
        }

        (await OverAsync(ContractStatuses.Sent, null)).Should().Be((null, null, null));
        (await OverAsync(ContractStatuses.Declined, Secret)).Should().Be((Day(Now.AddDays(-5)), null, "True"));
        (await OverAsync(ContractStatuses.Voided, null)).Should().Be((null, Day(Now.AddDays(-5)), null));
    }

    [Fact]
    public async Task ATaskSaysItsHourWhenSomebodyChoseOne()
    {
        await using var world = await OpenAsync();
        async Task<string?> DueAsync(DateTime due)
        {
            await world.App.ChangeAsync(db => db.TaskItems.Single(t => t.Id == world.Ids["task"]).DueDateUtc = due);
            return Fact(await world.RecordAsync(world.Vera.Client, "task"), "due");
        }

        (await DueAsync(new DateTime(2031, 1, 7, 0, 0, 0, DateTimeKind.Utc))).Should().Be("2031-01-07", "that is a day and no hour");
        (await DueAsync(new DateTime(2031, 1, 7, 8, 30, 0, DateTimeKind.Utc))).Should().Be("2031-01-07T08:30:00Z");
    }

    [Fact]
    public async Task ALostLeadSaysWhereAndWhy_AndIsNotToBeCalledForTheFirstTime()
    {
        var (saidNo, byStatus) = (Guid.NewGuid(), Guid.NewGuid());
        await using var world = await OpenAsync((w, db) =>
        {
            Lead LeadOf(Guid id, string status) => new() { Id = id, UserId = w.Anna.Id, OrganizationId = w.Club, Name = "Paul Blanc", Email = $"{id}@example.com", Status = status, CreatedAtUtc = Now, Version = Guid.NewGuid() };
            var lead = LeadOf(saidNo, "Contacted");
            lead.PipelineState = """{"outreachStatus":"contacted","contactOutcome":"not_interested","dropoutReason":"too_soon"}""";
            db.Leads.AddRange(lead, LeadOf(byStatus, "Lost / Not Interested"));
        });

        var no = await RecordAsync(world.Anna.Client, "lead", saidNo);
        var gone = await RecordAsync(world.Anna.Client, "lead", byStatus);

        (Fact(no, "step"), Fact(no, "nextStep"), Fact(no, "lossReason")).Should().Be(("Outreach", null, "Unable to Commit or Plan This Far in Advance"));
        (Fact(gone, "step"), Fact(gone, "nextStep")).Should().Be((null, null));
    }

    [Fact]
    public async Task WhoeverAskedNotToBeContactedIsMarkedOnAllTheirRecords()
    {
        await using var world = await OpenAsync();
        async Task<List<string?>> MarkedAsync()
        {
            var marks = new List<string?>();
            foreach (var kind in new[] { "contact", "lead", "applicant", "member" }) marks.Add(Fact(await world.RecordAsync(world.Vera.Client, kind), "doNotContact"));
            return marks;
        }

        (await MarkedAsync()).Should().Equal(null, null, null, null);
        await world.App.ChangeAsync(db =>
        {
            var kaethi = db.Contacts.Single(c => c.Id == world.Ids["contact"]);
            (kaethi.DoNotContact, kaethi.Email) = (true, "at-home@example.com"); // on her lead stands another address
            foreach (var address in new[] { "Theo@example.com", db.ClubMembers.Single(m => m.Id == world.Ids["member"]).Email.ToUpperInvariant() })
                db.Contacts.Add(new Contact { Id = Guid.NewGuid(), UserId = world.Anna.Id, OrganizationId = world.Club, Name = "T. Baumann", Email = address, DoNotContact = true, CreatedAtUtc = Now });
        });
        (await MarkedAsync()).Should().Equal(["True", "True", "True", "True"], "a member's by the address that is not shown");
    }

    [Fact]
    public async Task ACompanyNamesEveryoneThere_AndHowToReachThem()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            Contact Person(string name, string email, string? phone = null, bool stopped = false, bool archived = false, bool here = true) => new()
            {
                Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = name, Email = email, Phone = phone, DoNotContact = stopped, IsArchived = archived, CompanyId = here ? w.Ids["company"] : null, CreatedAtUtc = Now,
            };
            db.Contacts.AddRange(Person("Aline Gone", "aline@example.com", archived: true), Person("Beat Moser", "beat@example.com"), Person("Beat elsewhere", "BEAT@example.com", stopped: true, here: false), Person("Zoé Blanc", "", "+41 44 000 00 00"));
        });

        var company = await world.RecordAsync(world.Vera.Client, "company");

        var people = company.GetProperty("facts").GetProperty("people").EnumerateArray().ToList();
        people.Select(p => $"{p.GetProperty("name")}, {p.GetProperty("jobTitle")}, {p.GetProperty("email")}, {p.GetProperty("phone")}, {p.GetProperty("doNotContact")}, {p.GetProperty("archived")}").Should().Equal(
            "Beat Moser, , beat@example.com, , True, ", "Käthi Keller, Owner, kaethi@example.com, +41 79 302 78 63, , ", "Zoé Blanc, , , +41 44 000 00 00, , ", "Aline Gone, , aline@example.com, , , True");
        people[1].GetProperty("contactId").GetGuid().Should().Be(world.Ids["contact"]);
        Related(company).Where(r => r.Kind == "contact").Select(r => r.Title).Should().BeEquivalentTo(["Aline Gone", "Beat Moser", "Käthi Keller", "Zoé Blanc"], "they belong to it as its leads and deals do");
        Fact(company, "morePeople").Should().BeNull();
    }

    [Fact]
    public async Task ACompanySaysWhichMembershipsItHas_AndWhetherTheyRenew()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            ClubCorporateMembership Held(string name, int started, string status = CorporateMembershipStatuses.Active, bool notRenewing = false) => new()
            {
                Id = Guid.NewGuid(), OrganizationId = w.Club, CompanyId = w.Ids["company"], CompanyName = "Garage Perret SA", Name = name, Seats = 5, Status = status, NotRenewing = notRenewing,
                StartsAtUtc = Now.AddDays(started), RenewsAtUtc = Now.AddDays(started + 365),
            };
            var gold = Held("Corporate Gold", -90);
            db.ClubCorporateMemberships.AddRange(gold, Held("Crew", -60, notRenewing: true), Held("Trial", -30, CorporateMembershipStatuses.Ended));
            db.ClubCorporateNominees.Add(new ClubCorporateNominee { Id = Guid.NewGuid(), OrganizationId = w.Club, CorporateMembershipId = gold.Id, MemberId = w.Ids["member"], MemberName = "Bruno Aebi", AddedAtUtc = Now });
        });

        var company = await world.RecordAsync(world.Vera.Client, "company");

        Fact(company, "clubMembership").Should().Be($"Crew, Active, 0 of 5 seats taken, renews: no, it ends on {Day(Now.AddDays(305))}, no fee is entered; Corporate Gold, Active, 1 of 5 seats taken, renews: {Day(Now.AddDays(275))}, no fee is entered");
        Related(company).Should().Contain(("member", "Bruno Aebi"));
        // Their own day says nothing of a seat: it goes with the membership of the company.
        Fact(await world.RecordAsync(world.Vera.Client, "member"), "throughCompany").Should().Be($"Garage Perret SA, whose membership renews: {Day(Now.AddDays(275))}");
        await world.App.ChangeAsync(db => db.ClubCorporateMemberships.Single(m => m.Name == "Corporate Gold").NotRenewing = true);
        Fact(await world.RecordAsync(world.Vera.Client, "member"), "throughCompany").Should().Be($"Garage Perret SA, whose membership renews: no, it ends on {Day(Now.AddDays(275))}");

        await world.App.ChangeAsync(db => { foreach (var m in db.ClubCorporateMemberships.ToList()) m.Status = CorporateMembershipStatuses.Ended; });
        Fact(await world.RecordAsync(world.Vera.Client, "company"), "clubMembership").Should().Be("Trial, Ended", "without one that runs, the last one there was");
    }

    [Fact]
    public async Task ADealSaysHowLongItStoodInEachStage()
    {
        await using var world = await OpenAsync((w, db) => db.Deals.Single(d => d.Id == w.Ids["deal"]).ClosedReason = "Too dear");

        var deal = await world.RecordAsync(world.Anna.Client, "deal");

        deal.GetProperty("facts").GetProperty("stages").EnumerateArray()
            .Select(s => (s.GetProperty("stage").GetString(), s.GetProperty("days").GetInt32(), s.GetProperty("by").GetString()))
            .Should().Equal(("Talks", 10, "Ben Favre"), ("Offer", 20, "Anna Meier"));
        Fact(deal, "amount").Should().Be("CHF 12,500");
        Fact(deal, "lossReason").Should().BeNull("a deal that was opened again still holds why it was once lost");
        deal.GetProperty("facts").GetProperty("lineItems").EnumerateArray().Single().GetProperty("unitPrice").GetString().Should().Be("CHF 2,500");
        History(deal).Should().Equal("call. Wants to visit in January.");
    }

    [Fact]
    public async Task APrivateDealIsNobodyElses_NotEvenByItsTasksNotesAndContract()
    {
        await using var world = await OpenAsync((w, db) => db.Leads.Single(l => l.Id == w.Ids["lead"]).ConvertedToDealId = w.Hidden["deal"]);

        foreach (var client in new[] { world.Anna.Client, world.Vera.Client })
        {
            // The contract names only the lead, so it is on the deal that the lead became.
            foreach (var kind in LookKinds.All.Where(k => k != LookKinds.Contract))
                (await world.RecordAsync(client, kind)).GetRawText().Should().NotContain(Private, kind);
            foreach (var (kind, id) in world.Hidden.Append(new(LookKinds.Contract, world.Ids["contract"])))
                await (await client.GetAsync($"/api/assistant/look/record/{kind}/{id}")).ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found", kind);
        }
        foreach (var client in new[] { world.Ben.Client, world.Olivia.Client })
        {
            foreach (var (kind, id) in world.Hidden)
                (await RecordAsync(client, kind, id)).GetRawText().Should().Contain(Private, kind);
            Related(await world.RecordAsync(client, "company")).Should().Contain(("deal", "Regatta of the year")).And.Contain(("task", "Call about the Regatta"));
        }
    }

    [Fact]
    public async Task AFieldThatLinksToAPrivateDealNamesItToItsPeopleOnly()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            var field = new CustomFieldDefinition { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, EntityType = "company", Key = "main_deal", Label = "Main deal", Type = "link", LinkEntityType = "deal" };
            db.CustomFieldDefinitions.Add(field);
            db.CustomFieldEntries.Add(new CustomFieldEntry { Id = Guid.NewGuid(), OrganizationId = w.Club, OwnerUserId = w.Anna.Id, EntityType = "company", RecordId = w.Ids["company"], FieldId = field.Id, LinkId = w.Hidden["deal"] });
        });

        Fact(await world.RecordAsync(world.Ben.Client, "company"), "ownFields").Should().Contain("Regatta of the year");
        (await world.RecordAsync(world.Anna.Client, "company")).GetRawText().Should().NotContain("Main deal").And.NotContain($"{world.Hidden["deal"]}", "its id alone would say that there is one");
    }

    [Fact]
    public async Task AMemberSaysNothingOfMoneyNotesOrHowToReachThem_ButThatTheAppKnows_AndWhenTheyWereAndWillBeHere()
    {
        await using var world = await OpenAsync();

        var member = await world.RecordAsync(world.Vera.Client, "member");

        member.GetProperty("emails").GetArrayLength().Should().Be(0);
        member.GetProperty("phones").GetArrayLength().Should().Be(0);
        member.GetProperty("facts").EnumerateObject().Select(f => f.Name).Should().Equal("tier", "joined", "renews", "circles", "onlyInTheApp", "nextBooking", "nextEvents", "lastVisit");
        Fact(member, "onlyInTheApp").Should().Be("""["phone","email"]""");
        member.GetProperty("facts").GetProperty("nextBooking").GetProperty("space").GetString().Should().Be("Salon Bleu");
        member.GetProperty("facts").GetProperty("nextBooking").GetProperty("bookingId").GetGuid().Should().Be(world.Ids["booking"]);
        member.GetProperty("facts").GetProperty("nextEvents").EnumerateArray().Select(e => $"{e.GetProperty("name")}, {e.GetProperty("state")}").Should().Equal("Summer concert, Reserved");
        member.GetProperty("facts").GetProperty("lastVisit").GetDateTime().Should().BeCloseTo(Now.AddDays(-4), TimeSpan.FromSeconds(1));
        member.GetProperty("facts").GetProperty("circles").EnumerateArray().Select(c => c.GetString()).Should().Equal("Sailing", "Wine");
        Related(member).Should().Equal(("event", "Summer concert"), ("booking", "Salon Bleu, Bruno Aebi"), ("contact", "Käthi Keller"));
        History(member).Should().Equal("Bar, with 2 guests");
    }

    [Fact]
    public async Task ThatAMemberIsAtRiskIsSaidToWhoeverMaySeeThem_AndNeverWhy()
    {
        await using var world = await OpenAsync((w, db) => db.ClubMemberRisks.Add(new ClubMemberRisk
        {
            Id = Guid.NewGuid(), OrganizationId = w.Club, MemberId = w.Ids["member"], Score = 71, Level = RiskLevels.AtRisk, ComputedAtUtc = Now, FactorsJson = $$"""[{"key":"overdue","label":"{{Secret}}","points":40}]""",
        }));
        async Task<string?> RiskAsync(HttpClient client) => Fact(await world.RecordAsync(client, "member"), "riskOfLeaving");

        foreach (var (level, said) in new[] { (RiskLevels.AtRisk, "At risk"), (RiskLevels.Watch, "Watch"), (RiskLevels.Low, (string?)null) })
        {
            await world.App.ChangeAsync(db => db.ClubMemberRisks.Single().Level = level);
            foreach (var person in new[] { world.Olivia, world.Vera })
                (await RiskAsync(person.Client)).Should().Be(said);
        }
    }

    [Fact]
    public async Task APrivateEventSaysWhetherItFitsItsRooms_AndWhatStandsOnlyInTheApp()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            db.ClubPrivateEventLines.Add(new ClubPrivateEventLine { Id = Guid.NewGuid(), OrganizationId = w.Club, PrivateEventId = w.Ids["private_event"], Name = Secret, Quantity = 60, UnitPrice = SecretAmount });
            db.ClubPrivateEventGuests.Add(new ClubPrivateEventGuest { Id = Guid.NewGuid(), OrganizationId = w.Club, PrivateEventId = w.Ids["private_event"], Name = "Tilda Nyffeler", Email = $"{Secret}@example.com", Notes = Secret, AddedAtUtc = Now });
        });

        var wedding = await world.RecordAsync(world.Vera.Client, "private_event");

        (Fact(wedding, "guests"), Fact(wedding, "named"), Fact(wedding, "rooms")).Should().Be(("60", """["Tilda Nyffeler"]""", """["Salon Bleu, holds 24"]"""));
        Fact(wedding, "careful").Should().Be("60 guests are expected, and the rooms hold 24");
        (Fact(wedding, "menuEntered"), Fact(wedding, "depositAskedFor"), Fact(wedding, "remarkWritten")).Should().Be(("True", "False", "True"));
        // Its room is held for as many as it takes: those are places, and not the people who come.
        var room = wedding.GetProperty("related").EnumerateArray().Single(r => r.GetProperty("kind").GetString() == "booking");
        room.GetProperty("detail").GetString().Should().Contain("room for 6").And.NotContain("people");
        Fact(await RecordAsync(world.Vera.Client, "booking", room.GetProperty("id").GetGuid()), "people").Should().Be("60");
        Fact(await world.RecordAsync(world.Vera.Client, "booking"), "people").Should().Be("6");

        // "0 came" of a party that is over reads as if nobody had: at many nobody ticks the guests off.
        Fact(wedding, "came").Should().BeNull("it has not begun");
        await world.App.ChangeAsync(db => db.ClubPrivateEvents.Single(e => e.Id == world.Ids["private_event"]).StartAtUtc = Now.AddDays(-3));
        Fact(await world.RecordAsync(world.Vera.Client, "private_event"), "came").Should().Be("nobody was ticked off, which need not mean that nobody came");
        await world.App.ChangeAsync(db => db.ClubPrivateEventGuests.Single().CheckedInAtUtc = Now.AddDays(-3));
        Fact(await world.RecordAsync(world.Vera.Client, "private_event"), "came").Should().Be("1");
    }

    [Theory]
    [InlineData("In the salon bleu", "24")]
    [InlineData("Salon", "24")]
    [InlineData("Terrace", null)]
    [InlineData("", null)]
    public async Task AnEventSaysHowManyItsRoomHolds_WhereThatIsOneOfTheClubs(string place, string? holds)
    {
        await using var world = await OpenAsync((w, db) => db.ClubEvents.Single(e => e.Id == w.Ids["event"]).Location = place);

        var concert = await world.RecordAsync(world.Vera.Client, "event");

        (Fact(concert, "seats"), Fact(concert, "placeHolds")).Should().Be(("40", holds));
    }

    [Fact]
    public async Task AnApplicantSaysHowLongTheyWait_UntilSomebodyDecided_AndHowToReachThem_UntilTheyAreAMember()
    {
        await using var world = await OpenAsync();
        async Task<JsonElement> InAsync(string status, Guid? member = null)
        {
            await world.App.ChangeAsync(db =>
            {
                var application = db.ClubApplications.Single(a => a.Id == world.Ids["applicant"]);
                (application.Status, application.MemberId, application.SubmittedAtUtc) = (status, member, Workspaces.WorkspaceToday.AddDays(-20).AddHours(12));
                if (!ApplicationStatuses.ToDecide.Contains(status)) (application.ReviewedAtUtc, application.ReviewedByUserId) = (Now, world.Vera.Id);
            });
            return await world.RecordAsync(world.Vera.Client, "applicant");
        }

        Fact(await InAsync(ApplicationStatuses.Submitted), "waitingDays").Should().Be("20");
        Fact(await InAsync(ApplicationStatuses.UnderReview), "waitingDays").Should().Be("20");
        var decided = await InAsync(ApplicationStatuses.Waitlisted);
        (Fact(decided, "waitingDays"), Fact(decided, "onlyInTheApp"), decided.GetProperty("emails")[0].GetString()).Should().Be((null, null, "theo@example.com"));
        (Fact(decided, "decided"), Fact(decided, "answeredBefore")).Should().Be((Day(Now), null));
        var again = await InAsync(ApplicationStatuses.UnderReview);
        (Fact(again, "decided"), Fact(again, "decidedBy"), Fact(again, "answeredBefore")).Should().Be((null, null, Day(Now)), "it waits for a new answer");
        Fact(again, "answeredBeforeBy").Should().Be(Fact(decided, "decidedBy")).And.NotBeNull();
        var joined = await InAsync(ApplicationStatuses.Approved, world.Ids["member"]);
        (Fact(joined, "onlyInTheApp"), joined.GetProperty("emails").GetArrayLength()).Should().Be(("""["email"]""", 0));
    }

    [Fact]
    public async Task AMemberWhoCameToAnEventOrABookingHasItBesideTheLastVisit_AndHowOften()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            foreach (var (name, days) in new[] { ("Carols by the fire", -3), ("Regatta", -9) })
            {
                var ev = new ClubEvent { Id = Guid.NewGuid(), OrganizationId = w.Club, Name = name, Status = ClubEventStatuses.Completed, StartAtUtc = Now.AddDays(days), EndAtUtc = Now.AddDays(days).AddHours(2), CreatedAtUtc = Now, UpdatedAtUtc = Now };
                db.ClubEvents.Add(ev);
                db.ClubEventRegistrations.Add(new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = w.Club, EventId = ev.Id, MemberId = w.Ids["member"], Name = "Bruno Aebi", Status = RegistrationStatuses.CheckedIn, RegisteredAtUtc = Now });
            }
        });
        async Task<JsonElement> FactsAsync() => (await world.RecordAsync(world.Vera.Client, "member")).GetProperty("facts");

        var facts = await FactsAsync();
        facts.GetProperty("lastVisit").GetDateTime().Should().BeCloseTo(Now.AddDays(-4), TimeSpan.FromSeconds(1));
        facts.GetProperty("cameSince").GetString().Should().Be($"once: Carols by the fire (event), {Workspaces.WorkspaceToday.AddDays(-3):yyyy-MM-dd}", "the regatta was before the last visit");

        await world.App.ChangeAsync(db => db.ClubReservations.Add(new ClubReservation
        {
            Id = Guid.NewGuid(), OrganizationId = world.Club, MemberId = world.Ids["member"], MemberName = "Bruno Aebi", ResourceId = Guid.NewGuid(), ResourceName = "Salon Bleu", PartySize = 6,
            StartAtUtc = Now.AddDays(-1), EndAtUtc = Now.AddDays(-1).AddHours(2), Status = ReservationStatuses.Completed, CreatedAtUtc = Now, UpdatedAtUtc = Now,
        }));
        (await FactsAsync()).GetProperty("cameSince").GetString().Should().Be($"2 times, last: Salon Bleu (booking), {Workspaces.WorkspaceToday.AddDays(-1):yyyy-MM-dd}");
    }

    [Fact]
    public async Task TheHistoryOfAMemberHasTheirBookingsAndEvents_WithWhatBecameOfEach_AndTheOpenTasksThatNameThem()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            foreach (var (what, days, people, status) in new[] { ("Wine cellar", -20, 14, ReservationStatuses.Completed), ("Padel court", -9, 4, ReservationStatuses.Cancelled), ("Sauna", -7, 1, ReservationStatuses.NoShow), ("Terrace", -6, 2, ReservationStatuses.Confirmed) })
                db.ClubReservations.Add(new ClubReservation
                {
                    Id = Guid.NewGuid(), OrganizationId = w.Club, MemberId = w.Ids["member"], MemberName = "Bruno Aebi", ResourceId = Guid.NewGuid(), ResourceName = what, PartySize = people,
                    StartAtUtc = Now.AddDays(days), EndAtUtc = Now.AddDays(days).AddHours(2), Status = status, Notes = Secret, CreatedAtUtc = Now, UpdatedAtUtc = Now,
                });
            foreach (var (name, days, status, held) in new[] { ("Regatta", -12, RegistrationStatuses.CheckedIn, ClubEventStatuses.Completed), ("Advent market", -11, RegistrationStatuses.NoShow, ClubEventStatuses.Completed), ("Night walk", -10, RegistrationStatuses.Cancelled, ClubEventStatuses.Published), ("Called off", -8, RegistrationStatuses.Reserved, ClubEventStatuses.Cancelled) })
            {
                var ev = new ClubEvent { Id = Guid.NewGuid(), OrganizationId = w.Club, Name = name, Status = held, StartAtUtc = Now.AddDays(days), EndAtUtc = Now.AddDays(days).AddHours(2), CreatedAtUtc = Now, UpdatedAtUtc = Now };
                db.ClubEvents.Add(ev);
                db.ClubEventRegistrations.Add(new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = w.Club, EventId = ev.Id, MemberId = w.Ids["member"], Name = "Bruno Aebi", Status = status, RegisteredAtUtc = Now.AddDays(-30) });
            }
            var tasks = new[] { ("Member at risk: Bruno Aebi", TaskStatus.Todo), ("Thank Bruno Aebi", TaskStatus.Completed), ("Call Bruno", TaskStatus.Todo), ("Invite them for a coffee", TaskStatus.Todo), ("Win them back", TaskStatus.Todo) }.ToDictionary(t => t.Item1, t =>
                db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, AssigneeId = w.Anna.Id, Title = t.Item1, Status = t.Item2, DueDateUtc = Now.AddDays(2), CreatedAtUtc = Now }).Entity.Id);
            // Only the rule and the list of those at risk know whom these two are about.
            var rule = new AutomationRule { Id = Guid.NewGuid(), OrganizationId = w.Club, Name = "Welcome", Trigger = "member.created", ActionsJson = "[]" };
            var run = new AutomationRun { Id = Guid.NewGuid(), OrganizationId = w.Club, RuleId = rule.Id, RuleName = "Welcome", Trigger = "member.created", RecordType = "member", RecordId = w.Ids["member"], MemberId = w.Ids["member"] };
            db.AddRange(rule, run, new AutomationRunStep { Id = Guid.NewGuid(), OrganizationId = w.Club, RunId = run.Id, StepType = "create_task", Summary = "", TaskId = tasks["Invite them for a coffee"], AtUtc = Now });
            db.ClubMemberRisks.Add(new ClubMemberRisk { Id = Guid.NewGuid(), OrganizationId = w.Club, MemberId = w.Ids["member"], Level = RiskLevels.AtRisk, SaveTaskId = tasks["Win them back"] });
        });

        var member = await world.RecordAsync(world.Vera.Client, "member");

        member.GetProperty("history").EnumerateArray().Select(h => $"{h.GetProperty("what")}: {h.GetProperty("text")}").Should().Equal(
            "visit: Bar, with 2 guests", "booking: Terrace, 2 people, nobody marked whether they came", "booking: Sauna, 1 person, did not come", "booking: Padel court, 4 people, cancelled", "event: Night walk, cancelled",
            "event: Advent market, did not come", "event: Regatta", "booking: Wine cellar, 14 people");
        Related(member).Where(r => r.Kind == "task").Select(r => r.Title).Should().BeEquivalentTo("Member at risk: Bruno Aebi", "Invite them for a coffee", "Win them back");
        member.GetProperty("related").EnumerateArray().First(r => r.GetProperty("title").GetString() == "Invite them for a coffee").GetProperty("detail").GetString().Should().Be("due, Anna Meier");
        // And the other way round: whoever opens such a task, lists the tasks or looks for the name reads whom it is about.
        var ids = member.GetProperty("related").EnumerateArray().Where(r => r.GetProperty("kind").GetString() == "task").ToDictionary(r => r.GetProperty("title").GetString()!, r => r.GetProperty("id").GetGuid());
        foreach (var task in new[] { "Invite them for a coffee", "Win them back" }) Related(await RecordAsync(world.Vera.Client, "task", ids[task])).Should().Equal(("member", "Bruno Aebi"));
        async Task<List<string>> About(object question) => (await AskAsync(world.Vera.Client, "work", question)).GetProperty("items").EnumerateArray()
            .Select(t => $"{t.GetProperty("title")}: {string.Join(", ", t.GetProperty("about").EnumerateArray().Select(a => $"{a.GetProperty("kind")} {a.GetProperty("name")}"))}").Order().ToList();
        (await About(new { what = "tasks", who = "team", words = "aebi" })).Should().Equal("Invite them for a coffee: member Bruno Aebi", "Member at risk: Bruno Aebi: ", "Win them back: member Bruno Aebi");
        (await About(new { what = "tasks", who = "team", take = 100 })).Should().Contain("Invite them for a coffee: member Bruno Aebi").And.Contain("Win them back: member Bruno Aebi").And.Contain("Call Bruno: ");
        // Without the club there are no members to name.
        (await world.Olivia.Client.PutAsync($"/api/organizations/{world.Club}/modules", JsonContent.Create(new { club = false }))).EnsureSuccessStatusCode();
        (await About(new { what = "tasks", who = "team", take = 100 })).Should().Contain("Invite them for a coffee: ").And.Contain("Win them back: ");
    }

    [Fact]
    public async Task WhatWasCalledOffIsNotWhatAMemberComesForNext()
    {
        await using var world = await OpenAsync((w, db) => db.ClubReservations.Add(new ClubReservation
        {
            Id = Guid.NewGuid(), OrganizationId = w.Club, MemberId = w.Ids["member"], MemberName = "Bruno Aebi", ResourceId = Guid.NewGuid(), ResourceName = "Sauna", PartySize = 2,
            StartAtUtc = Now.AddHours(2), EndAtUtc = Now.AddHours(3), Status = ReservationStatuses.Cancelled, CreatedAtUtc = Now, UpdatedAtUtc = Now,
        }));

        var member = await world.RecordAsync(world.Vera.Client, "member");

        member.GetProperty("facts").GetProperty("nextBooking").GetProperty("space").GetString().Should().Be("Salon Bleu");
        member.GetRawText().Should().NotContain("Sauna");
    }

    [Fact]
    public async Task AMemberWhoWasErasedIsAnsweredLikeOneThatNeverWas()
    {
        await using var world = await OpenAsync((w, db) => db.ClubMembers.Single(m => m.Id == w.Ids["member"]).ErasedAtUtc = Now);

        var member = await world.Vera.Client.GetAsync($"/api/assistant/look/record/member/{world.Ids["member"]}");

        await member.ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found");
    }

    [Fact]
    public async Task AnEventCountsItsSeatsAsItsPageDoes()
    {
        await using var world = await OpenAsync();
        using var page = await ClaudeDoor.JsonAsync(await world.Anna.Client.GetAsync($"/api/events/{world.Ids["event"]}"));

        var concert = await world.RecordAsync(world.Anna.Client, "event");

        Fact(concert, "taken").Should().Be("4", "one member and three seats without a name").And.Be(page.RootElement.GetProperty("registeredCount").ToString());
        Fact(concert, "free").Should().Be("36").And.Be(page.RootElement.GetProperty("seatsLeft").ToString());
        Fact(concert, "waiting").Should().Be("1").And.Be(page.RootElement.GetProperty("waitlistCount").ToString());
        Fact(concert, "came").Should().BeNull("it has not begun, and nobody stayed away");
        Fact(concert, "guests").Should().Be("""["Guest of Bruno, number 1 on the waiting list"]""", "guests have no record of their own; members stand under what belongs to it");
        await world.App.ChangeAsync(db =>
        {
            db.ClubEventRegistrations.Single(r => r.Status == RegistrationStatuses.Waitlisted).Email = null;
            for (var i = 0; i < 31; i++)
                db.ClubEventRegistrations.Add(new ClubEventRegistration { Id = Guid.NewGuid(), OrganizationId = world.Club, EventId = world.Ids["event"], Name = $"Guest {i}", HostName = "Bruno Aebi", Email = "guest@example.com", Status = RegistrationStatuses.Reserved, RegisteredAtUtc = Now.AddMinutes(1 + i) });
        });
        var guests = (await world.RecordAsync(world.Anna.Client, "event")).GetProperty("facts").GetProperty("guests").EnumerateArray().Select(g => g.GetString()).ToList();
        guests.Take(2).Append(guests[^1]).Should().Equal("Guest of Bruno, number 1 on the waiting list, no e-mail entered", "Guest 0, Reserved, guest of Bruno Aebi", "and 2 more");
    }

    [Fact]
    public async Task WhatNobodyWasGivenSaysWhoMadeIt()
    {
        await using var world = await OpenAsync();
        async Task GivenToAsync(Guid? person, string? owner, string? madeBy)
        {
            await world.App.ChangeAsync(db =>
            {
                (db.Deals.Single(d => d.Id == world.Ids["deal"]).AssigneeId, db.TaskItems.Single(t => t.Id == world.Ids["task"]).AssigneeId) = (person, person);
                db.Leads.Single(l => l.Id == world.Ids["lead"]).AssignedToUserId = person;
            });
            foreach (var kind in new[] { "deal", "task", "lead" })
            {
                var record = await world.RecordAsync(world.Ben.Client, kind);
                (Fact(record, "owner"), Fact(record, "madeBy")).Should().Be((owner, madeBy), kind);
            }
        }

        await GivenToAsync(world.Ben.Id, "Ben Favre", null);
        await GivenToAsync(null, null, "Anna Meier");
        (await world.RecordAsync(world.Ben.Client, "lead")).GetProperty("related").EnumerateArray().Single(r => r.GetProperty("kind").GetString() == "task")
            .GetProperty("detail").GetString().Should().Be("late, given to nobody, made by Anna Meier");
    }

    [Fact]
    public async Task ATaskKeepsItsDescriptionInTheApp()
    {
        await using var world = await OpenAsync();

        var task = await world.RecordAsync(world.Anna.Client, "task");

        Fact(task, "moreInTheApp").Should().Be("True", "a rule writes there why a member is at risk or what they owe");
        Fact(task, "late").Should().Be("True");
        History(task).Should().Equal("She prefers French.");
    }

    [Theory]
    [InlineData(0, "due, Anna Meier")]
    [InlineData(-1, "late, Anna Meier")]
    public async Task ATaskIsLateOnceItsWholeDayHasPassed(int days, string said)
    {
        await using var world = await OpenAsync((w, db) => db.TaskItems.Single(t => t.Id == w.Ids["task"]).DueDateUtc = Workspaces.WorkspaceToday.AddDays(days));

        var lead = await world.RecordAsync(world.Anna.Client, "lead");
        var task = await world.RecordAsync(world.Anna.Client, "task");

        lead.GetProperty("related").EnumerateArray().Single(r => r.GetProperty("kind").GetString() == "task").GetProperty("detail").GetString().Should().Be(said);
        Fact(task, "late").Should().Be(days < 0 ? "True" : null);
    }

    [Fact]
    public async Task ALongRecordGivesTheNewest_AndCountsTheRest()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            for (var i = 1; i <= 40; i++)
            {
                db.Contacts.Add(new Contact { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Name = $"Guest {i}", Email = $"guest{i}@example.com", CompanyId = w.Ids["company"], CreatedAtUtc = Now.AddMinutes(i) });
                db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = w.Anna.Id, OrganizationId = w.Club, Type = "note", Body = $"Note {i}", DealId = w.Ids["deal"], OccurredAtUtc = Now.AddDays(-2).AddMinutes(i) });
            }
        });

        var company = await world.RecordAsync(world.Anna.Client, "company");

        History(company).Should().Equal(["meeting. Coffee, and a walk through the harbour.", .. Enumerable.Range(22, 19).Reverse().Select(i => $"Note {i}")]);
        company.GetProperty("moreHistory").GetInt32().Should().Be(21 + 3, "the other notes, the note, the call and the e-mail");
        Related(company).Should().HaveCount(30).And.Contain(("deal", "Company membership"), "a hundred contacts must not hide the deals");
        company.GetProperty("moreRelated").GetInt32().Should().Be(41 + 4 - 30, "the contacts, and a lead, a deal, a task and a private event");
        company.GetProperty("facts").GetProperty("people").GetArrayLength().Should().Be(30);
        Fact(company, "morePeople").Should().Be("11");
    }

    [Theory]
    [InlineData("sales", "lead deal contract")]
    [InlineData("club", "member applicant event private_event booking space")]
    public async Task WhatBelongsToAModuleThatIsOffSaysSo_AndIsNotNamedOnOtherRecords(string module, string kinds)
    {
        await using var world = await OpenAsync();
        await world.SwitchOffAsync(module);

        // Of one that is there and of one that never was: the answer is about the module, and says nothing of what is in it.
        foreach (var kind in kinds.Split(' '))
            foreach (var id in new[] { world.Ids[kind], Guid.NewGuid() })
                await (await world.Vera.Client.GetAsync($"/api/assistant/look/record/{kind}/{id}")).ShouldSayItIsOffAsync(module, kind);
        foreach (var kind in LookKinds.All.Except(kinds.Split(' ')))
        {
            var record = await world.RecordAsync(world.Olivia.Client, kind);
            Related(record).Select(r => r.Kind).Should().NotIntersectWith(kinds.Split(' '), kind);
            record.GetRawText().Should().NotContainAny(kinds.Split(' ').Select(gone => world.Ids[gone].ToString()));
            if (kind == "meeting") record.GetProperty("facts").GetRawText().Should().NotContain("harbour", "they typed it on the website, so it must not pass for the team's words");
        }
    }

    [Fact]
    public async Task ARecordOfAnotherWorkspaceIsAnsweredLikeOneThatNeverWas_AndAnUnknownKindIsNamed()
    {
        await using var world = await OpenAsync();
        var (stranger, strangerId) = await Workspaces.SignInAsync(world.App, "eve@example.com");
        stranger.In(await Workspaces.CreateAsync(world.App, strangerId, "Hill Club"));

        foreach (var kind in LookKinds.All)
        {
            var theirs = await stranger.GetAsync($"/api/assistant/look/record/{kind}/{world.Ids[kind]}");
            var nobodys = await stranger.GetAsync($"/api/assistant/look/record/{kind}/{Guid.NewGuid()}");
            await theirs.ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found", kind);
            (await theirs.Content.ReadAsStringAsync()).Should().Be(await nobodys.Content.ReadAsStringAsync());
        }
        var invoice = await world.Anna.Client.GetAsync($"/api/assistant/look/record/invoice/{Guid.NewGuid()}");
        await invoice.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "unknown_choice");
        (await invoice.Content.ReadAsStringAsync()).Should().Contain("private_event", "it says what there is");
    }

    // ── people and words ───────────────────────────────────────────────────

    [Fact]
    public async Task ColleaguesAreANameATeamTheirRoleInWords_AndWhetherTheyCanBeGivenWork()
    {
        await using var world = await OpenAsync((w, db) =>
            db.OrganizationMembers.Single(m => m.UserId == w.Ben.Id).PermissionPreset = MemberPermissions.FrontDeskPreset.Key);

        var people = await ReadAsync(await world.Vera.Client.GetAsync("/api/assistant/look/people"));

        people.GetRawText().Should().NotContain("@", "how to reach a colleague is not Claude's to say, where the name says who it is");
        people.GetProperty("items").EnumerateArray().Should().OnlyContain(p => p.EnumerateObject().Select(f => f.Name).SequenceEqual(
            new[] { "id", "name", "team", "mayGetWork", "role", "mayDo", "mayRunFrontDesk", "mayManageMembers", "mayDelete", "seesAllDeals", "email" }));
        people.GetProperty("items").EnumerateArray().Select(p => (p.GetProperty("name").GetString(), p.GetProperty("team").GetString(), p.GetProperty("mayGetWork").GetBoolean(), p.GetProperty("role").GetString()))
            .Should().Equal(("Anna Meier", "Riviera", true, "Sales rep, changed"), ("Ben Favre", null, false, "Front desk"), ("Olivia Roth", null, true, "Owner"), ("Vera Lang", null, false, "Read-only accountant"));
        people.GetProperty("items").EnumerateArray().Take(2).Select(p => p.GetProperty("mayDo").GetString()).Should().Equal(
            ["May create or edit records, delete records, export lists, take payments or charge accounts, manage club members, run the front desk.", "Checks members in, takes reservations, runs tabs and redeems gift cards. Reads the rest."],
            "of permissions that were changed the name of the role says too little");
        people.GetProperty("items").EnumerateArray().Select(p => (p.GetProperty("mayRunFrontDesk").GetBoolean(), p.GetProperty("mayManageMembers").GetBoolean())).Should().Equal(
            [(true, true), (true, false), (true, true), (false, false)], "whoever may not book a space can be told who does it");
        (await RecordAsync(world.Vera.Client, "colleague", world.Ben.Id)).GetProperty("facts").GetProperty("role").GetString().Should().Be("Front desk");
    }

    /// <summary>
    /// "Sees all deals" and "may delete" are said as the app decides them: by the rule that every deal is read through, and by the
    /// answer to a deletion. For every role there is, for permissions the owner chose one by one, and for members from before roles had any.
    /// </summary>
    private static async Task RightsAsync(FindWorld world)
    {
        static string Own(params string[] permissions) => MemberPermissions.Format(permissions);
        var memberships = MemberPermissions.Presets.Where(p => p != MemberPermissions.Owner).Select(p => (Name: p.Key, p.Role, Preset: (string?)p.Key, Own: (string?)null))
            .Concat(new[] { OrgMemberRole.Manager, OrgMemberRole.Member, OrgMemberRole.Viewer }.Select(role => ($"from before presets, {role}", role, (string?)null, (string?)null)))
            .Concat(new (string, OrgMemberRole, string?, string?)[]
            {
                ("a rep who sees all", OrgMemberRole.Member, "sales_rep", Own(MemberPermissions.EditRecords, MemberPermissions.SeeAllDeals)),
                ("a rep who deletes", OrgMemberRole.Member, "sales_rep", Own(MemberPermissions.EditRecords, MemberPermissions.DeleteRecords)),
                ("a desk that deletes", OrgMemberRole.Member, "front_desk", Own(MemberPermissions.FrontDesk, MemberPermissions.DeleteRecords)),
                ("a manager with less", OrgMemberRole.Member, "manager", Own(MemberPermissions.EditRecords, MemberPermissions.FrontDesk)),
                ("a reader without deals", OrgMemberRole.Viewer, "read_only", Own()),
            });

        var said = new HashSet<(bool SeesAll, bool MayDelete)>();
        async Task AsTheAppDecidesAsync((HttpClient Client, Guid Id) person, string name)
        {
            var told = (await ReadAsync(await world.Ben.Client.GetAsync("/api/assistant/look/people"))).GetProperty("items").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == person.Id);
            bool May(string right) => told.GetProperty(right).GetBoolean();
            var (seesAll, mayDelete) = (May("seesAllDeals"), May("mayDelete"));
            said.Add((seesAll, mayDelete));

            seesAll.Should().Be(await world.App.Services.Read(db => db.OrganizationMembers.Where(m => m.OrganizationId == world.Club && m.UserId == person.Id).Any(DealVisibility.SeesAllDeals)), name);
            (await person.Client.GetAsync($"/api/deals/{world.Hidden["deal"]}")).StatusCode.Should().Be(seesAll ? HttpStatusCode.OK : HttpStatusCode.NotFound, name);

            // What somebody may not work on at all, they may not delete either.
            var (task, visit) = (Guid.NewGuid(), Guid.NewGuid());
            await world.App.ChangeAsync(db =>
            {
                db.TaskItems.Add(new TaskItem { Id = task, UserId = world.Anna.Id, OrganizationId = world.Club, Title = "Order wine", CreatedAtUtc = Now });
                db.ClubVisits.Add(new ClubVisit { Id = visit, OrganizationId = world.Club, MemberId = world.Ids["member"], MemberName = "Bruno Aebi", Venue = "Bar", VisitedAtUtc = Now });
            });
            foreach (var (address, mayWorkOnIt) in new[] { ($"tasks/{task}", May("mayGetWork")), ($"visits/{visit}", May("mayRunFrontDesk")) })
                (await person.Client.DeleteAsync($"/api/{address}")).StatusCode.Should().Be(mayWorkOnIt && mayDelete ? HttpStatusCode.NoContent : HttpStatusCode.Forbidden, $"{name}: {address}");
        }

        await AsTheAppDecidesAsync(world.Olivia, "the owner");
        foreach (var (name, role, preset, own) in memberships)
        {
            await world.App.ChangeAsync(db =>
            {
                var vera = db.OrganizationMembers.Single(m => m.OrganizationId == world.Club && m.UserId == world.Vera.Id);
                (vera.Role, vera.PermissionPreset, vera.Permissions) = (role, preset, own);
            });
            await AsTheAppDecidesAsync(world.Vera, name);
        }
        said.Should().HaveCount(4, "one says nothing of the other");
    }

    [Fact]
    public async Task WhoSeesAllDealsAndWhoMayDeleteIsSaidAsTheAppDecidesIt()
    {
        await using var world = await OpenAsync();
        await RightsAsync(world);
    }

    [SqlServerFact]
    public Task WhoSeesAllDealsAndWhoMayDeleteIsSaidAsTheAppDecidesIt_OnSqlServer() => OnSqlServerAsync(RightsAsync);

    [Fact]
    public async Task ColleaguesOfOneNameAreToldApartByTheirAddress_AndOfNobodyElseOneIsTold()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            db.Users.Single(u => u.Id == w.Vera.Id).Name = "ANNA  Méier";
            // Neither a contact nor somebody of another workspace shares a name with a colleague.
            db.Contacts.Single(c => c.Id == w.Ids["contact"]).Name = "Ben Favre";
            var (elsewhere, stranger) = (Guid.NewGuid(), Guid.NewGuid());
            db.Users.Add(new User { Id = stranger, Name = "Olivia Roth", Email = "roth@hill.example", CreatedAtUtc = Now });
            db.Organizations.Add(new Organization { Id = elsewhere, Name = "Hill Club", OwnerUserId = stranger, CreatedAtUtc = Now });
            db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = elsewhere, UserId = stranger, Role = OrgMemberRole.Owner, JoinedAtUtc = Now });
        });

        var people = await ReadAsync(await world.Ben.Client.GetAsync("/api/assistant/look/people"));
        people.GetProperty("items").EnumerateArray().ToDictionary(p => p.GetProperty("id").GetGuid(), p => p.GetProperty("email").GetString()).Should().BeEquivalentTo(new Dictionary<Guid, string?>
        {
            [world.Anna.Id] = "anna@example.com", [world.Vera.Id] = "vera@example.com", [world.Ben.Id] = null, [world.Olivia.Id] = null,
        });
        foreach (var ((_, id), address) in new[] { (world.Anna, "anna@example.com"), (world.Vera, "vera@example.com"), (world.Ben, null), (world.Olivia, null) })
            Fact(await RecordAsync(world.Ben.Client, "colleague", id), "email").Should().Be(address);

        async Task<List<string?>> FoundAsync(string name) => (await AskAsync(world.Ben.Client, "search", new { words = new[] { name }, kinds = new[] { "colleague", "contact" } }))
            .GetProperty("found").EnumerateArray().Select(h => $"{h.GetProperty("kind")} {h.GetProperty("title")}: {h.GetProperty("detail")}").ToList()!;
        (await FoundAsync("Anna Meier")).Should().BeEquivalentTo("colleague Anna Meier: anna@example.com, Riviera", "colleague ANNA  Méier: vera@example.com");
        (await FoundAsync("Ben Favre")).Should().HaveCount(2).And.NotContain(hit => hit!.Contains('@'));
    }

    [Fact]
    public async Task TheChoicesAreTheWorkspacesOwnWords_AndLookingDoesNotMakeAny()
    {
        await using var world = await OpenAsync((w, db) =>
        {
            db.LeadStatuses.AddRange(new[] { "New", "Contacted" }.Select((name, i) => new LeadStatus { Id = Guid.NewGuid(), OrganizationId = w.Club, Name = name, DisplayOrder = i }));
            db.Deals.Single(d => d.Id == w.Ids["deal"]).Currency = "EUR";
            db.Deals.Single(d => d.Id == w.Hidden["deal"]).Currency = "USD";
        });

        var choices = await ReadAsync(await world.Anna.Client.GetAsync("/api/assistant/look/choices"));

        List<string?> Words(string name) => choices.GetProperty(name).EnumerateArray().Select(w => w.GetString()).ToList();
        Words("leadStatuses").Should().Equal(["New", "Contacted", "Connected"], "a lead still holds one that was taken off the list");
        Words("tags").Should().Equal("Sailor");
        Words("currencies").Should().Equal(["CHF", "EUR"], "a private deal of somebody else's is not to be guessed from its currency");
        var pipeline = choices.GetProperty("pipelines").EnumerateArray().Single();
        pipeline.GetProperty("stages").EnumerateArray().Select(s => (s.GetProperty("name").GetString(), s.GetProperty("won").GetBoolean(), s.GetProperty("lost").GetBoolean()))
            .Should().Equal(("Offer", false, false), ("Talks", false, false), ("Won", true, false), ("Lost", false, true));
        var space = choices.GetProperty("spaces").EnumerateArray().Single();
        (space.GetProperty("id").GetGuid(), space.GetProperty("capacity").GetInt32(), space.GetProperty("deposit").GetString()).Should().Be((world.Ids["space"], 24, "CHF 50"));
        Words("tiers").Should().NotBeEmpty("a club without a catalogue uses the usual tiers");
        (await world.App.Services.Read(db => db.ClubCatalogItems.Count())).Should().Be(0, "the catalogue page writes them when it is opened, and looking up must not");
    }

    [Fact]
    public async Task TheChoicesOfAModuleThatIsOffAreLeftOut()
    {
        await using var world = await OpenAsync();
        await world.SwitchOffAsync("club");
        var sales = await ReadAsync(await world.Olivia.Client.GetAsync("/api/assistant/look/choices"));
        await world.SwitchOffAsync("sales");
        var club = await ReadAsync(await world.Olivia.Client.GetAsync("/api/assistant/look/choices"));

        static IEnumerable<string> Given(JsonElement choices) => choices.EnumerateObject().Where(c => c.Value.ValueKind != JsonValueKind.Null).Select(c => c.Name);
        Given(sales).Should().Equal("leadStatuses", "leadSources", "leadLossReasons", "dealLossReasons", "trackerSteps", "pipelines", "tags", "currencies");
        Given(club).Should().Equal("tags", "tiers", "currencies", "spaces");
    }
}
