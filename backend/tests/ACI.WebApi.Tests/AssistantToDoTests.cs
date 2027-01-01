using System.Net;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.ClubTeam;
using static ACI.WebApi.Tests.Helpers.Workspaces;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.WebApi.Tests;

/// <summary>What there is to do, as Claude looks through it: tasks, next steps, meetings to answer, contracts that are out, and whom sequences write to.</summary>
public class AssistantToDoTests
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private static readonly TimeZoneInfo Zone = RegionalSettings.ZoneOf(null);

    private static DateOnly On(int days) => RegionalSettings.TodayIn(Zone, Now).AddDays(days);
    private static DateTime Start(int days) => RegionalSettings.StartOfDayUtc(On(days), Zone);
    private static string Day(int days) => On(days).ToString("yyyy-MM-dd");

    private static IEnumerable<string> Names(JsonElement answer, string field = "title") => answer.GetProperty("items").EnumerateArray().Select(i => i.GetProperty(field).GetString()!);

    private static int Total(JsonElement answer) => answer.GetProperty("total").GetInt32();

    /// <summary>What a question about one of the lists leaves, in this order.</summary>
    private static async Task<JsonElement> LeavesAsync(HttpClient who, string what, object question, string field, params string[] names)
    {
        var asked = JsonSerializer.SerializeToElement(question, Json).EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value);
        asked["what"] = what;
        var answer = await LookAsync(who, "work", asked);
        Names(answer, field).Should().Equal(names, $"{what} {JsonSerializer.Serialize(question, Json)}");
        Total(answer).Should().Be(names.Length);
        return answer;
    }

    /// <summary>On both hosts: whose tasks they are, which are late, and what each filter leaves.</summary>
    private static async Task TasksAsync(ClubTeam team)
    {
        var (company, contact, lead, secret) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await team.App.ChangeAsync(db =>
        {
            db.Companies.Add(new Company { Id = company, UserId = team.OwnerId, OrganizationId = team.Org, Name = "Müller & Söhne", CreatedAtUtc = Now });
            db.Contacts.Add(new Contact { Id = contact, UserId = team.OwnerId, OrganizationId = team.Org, Name = "Zoë Müller", Email = "zoe@example.com", Phone = "+41 44 555 01 01", CompanyId = company, CreatedAtUtc = Now });
            db.Leads.Add(new Lead { Id = lead, UserId = team.OwnerId, OrganizationId = team.Org, Name = "Ueli Örtli", Email = "ueli@example.com", Phone = "+41 44 555 02 02", LastContactedAt = Start(-3), Status = "New", CreatedAtUtc = Now });
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, ContactId = contact, Type = "meeting", OccurredAtUtc = Start(-4), CreatedAtUtc = Now });
            db.Deals.Add(new Deal { Id = secret, UserId = team.OwnerId, OrganizationId = team.Org, Name = "The founder's secret", Value = "", IsPrivate = true, CreatedAtUtc = Now });

            Task("Call the bank", t => { t.AssigneeId = team.RepId; t.DueDateUtc = Start(0).AddMinutes(-1); t.Priority = TaskPriority.Low; });
            Task("Send the flowers", t => { t.AssigneeId = team.RepId; t.DueDateUtc = Start(0).AddHours(15); t.ContactId = contact; t.Status = TaskStatus.InProgress; });
            Task("Order chairs", t => { t.AssigneeId = team.RepId; t.DueDateUtc = Start(0).AddHours(15); t.Priority = TaskPriority.High; });
            Task("No day yet", t => { t.UserId = team.RepId; t.LeadId = lead; t.Description = "Owes CHF 4,000"; });
            Task("Made for nobody", t => t.DueDateUtc = Start(-8).AddHours(9).AddSeconds(7));
            Task("About the secret", t => { t.AssigneeId = team.OwnerId; t.DealId = secret; t.DueDateUtc = Start(3); });
            Task("Finished last week", t => { t.AssigneeId = team.RepId; t.DueDateUtc = Start(-20); t.Status = TaskStatus.Completed; t.Completed = true; t.CompletedAtUtc = Start(-6); });
            Task("Finished long ago", t => { t.AssigneeId = team.RepId; t.DueDateUtc = Start(-6); t.Status = TaskStatus.Completed; t.Completed = true; t.CompletedAtUtc = Start(-40); });
            Task("Called off", t => { t.AssigneeId = team.RepId; t.DueDateUtc = Start(-2); t.Status = TaskStatus.Cancelled; });

            void Task(string title, Action<TaskItem> more)
            {
                var task = new TaskItem { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Title = title, CreatedAtUtc = Now };
                more(task);
                db.TaskItems.Add(task);
            }
        });
        Task<JsonElement> Leaves(HttpClient who, object question, params string[] tasks) => LeavesAsync(who, "tasks", question, "title", tasks);

        // One's own, as the Tasks page counts them: given to me, or made by me and given to nobody.
        await Leaves(team.Rep, new { }, "Call the bank", "Order chairs", "Send the flowers", "No day yet");
        await Leaves(team.Owner, new { }, "Made for nobody", "About the secret");
        await Leaves(team.Owner, new { who = team.RepId }, "Call the bank", "Order chairs", "Send the flowers", "No day yet");
        await Leaves(team.Rep, new { who = "team" }, "Made for nobody", "Call the bank", "Order chairs", "Send the flowers", "No day yet");
        await Leaves(team.Rep, new { who = team.OwnerId }, "Made for nobody");
        (await Leaves(team.Rep, new { who = "Nobody" }, "Made for nobody", "No day yet")).GetProperty("who").GetString().Should().Be("nobody", "whoever made them");
        foreach (var (who, scope) in new[] { (team.Rep, "me"), (team.Owner, "team") })
        {
            using var page = await ClaudeDoor.JsonAsync(await who.GetAsync($"/api/tasks?pageSize=100&status=todo&scope={(scope == "me" ? "mine" : "team")}"));
            Total(await LookAsync(who, "work", new { what = "tasks", who = scope, status = "todo" })).Should().Be(page.RootElement.GetProperty("totalCount").GetInt32());
        }

        await Leaves(team.Rep, new { late = true }, "Call the bank");
        await Leaves(team.Rep, new { late = false }, "Order chairs", "Send the flowers", "No day yet");
        await Leaves(team.Rep, new { status = "completed" }, "Finished last week", "Finished long ago");
        await Leaves(team.Rep, new { status = "completed", from = Day(-7), to = Day(-6) }, "Finished last week");
        await Leaves(team.Rep, new { status = "Cancelled" }, "Called off");
        await Leaves(team.Rep, new { status = "in_progress" }, "Send the flowers");
        await Leaves(team.Rep, new { status = "all", priority = "HIGH" }, "Order chairs");
        await Leaves(team.Rep, new { from = Day(0), to = Day(0) }, "Order chairs", "Send the flowers");
        await Leaves(team.Rep, new { words = "zoe FLOWERS" }, "Send the flowers");
        await Leaves(team.Rep, new { words = "ortli" }, "No day yet");
        // Looked for by its words or by its record, a task can be anybody's.
        (await Leaves(team.Rep, new { words = "for nobody" }, "Made for nobody")).GetProperty("who").GetString().Should().Be("team");
        await Leaves(team.Owner, new { record = new { kind = "lead", id = lead } }, "No day yet");
        await Leaves(team.Rep, new { words = "for nobody", who = "me" });
        await Leaves(team.Rep, new { calls = true }, "Call the bank");
        await Leaves(team.Rep, new { calls = false, late = true });
        await Leaves(team.Rep, new { record = new { kind = "company", id = company } }, "Send the flowers");
        await Leaves(team.Rep, new { record = new { kind = "lead", id = lead }, who = "team" }, "No day yet");
        await Leaves(team.Owner, new { record = new { kind = "deal", id = secret } }, "About the secret");

        var flowers = (await LookAsync(team.Rep, "work", new { what = "tasks", words = "flowers" })).GetProperty("items")[0];
        flowers.GetProperty("due").GetString().Should().Be($"{Start(0).AddHours(15):yyyy-MM-ddTHH:mm:ss}Z");
        flowers.GetProperty("late").GetBoolean().Should().BeFalse("the day is not over");
        flowers.GetProperty("assignee").GetString().Should().Be("René Rep");
        flowers.GetProperty("about")[0].GetProperty("name").GetString().Should().Be("Zoë Müller");
        (flowers.GetProperty("phone").GetString(), flowers.GetProperty("lastContact").GetString(), flowers.GetProperty("madeBy").GetString()).Should().Be(("+41 44 555 01 01", $"{Day(-4)}, meeting, Olga Owner", null));
        var nobodys = (await LookAsync(team.Owner, "work", new { what = "tasks", words = "no day yet" })).GetProperty("items")[0];
        (nobodys.GetProperty("phone").GetString(), nobodys.GetProperty("lastContact").GetString(), nobodys.GetProperty("madeBy").GetString()).Should().Be(("+41 44 555 02 02", $"{Day(-3)}, how is not known", "René Rep"));
        (await LookAsync(team.Rep, "work", new { what = "tasks", words = "for nobody" })).GetProperty("items")[0].GetProperty("due").GetString().Should().Be(Day(-8), "nobody chooses the second: a rule made it, so many days later");
        var late = (await LookAsync(team.Rep, "work", new { what = "tasks", late = true })).GetProperty("items")[0];
        late.GetProperty("due").GetString().Should().Be(Day(-1), "the last minute of a day stands for all of it");
        late.GetProperty("late").GetBoolean().Should().BeTrue();

        var hidden = await team.Rep.PostAsync("/api/assistant/look/work", Body(new { what = "tasks", who = "team", record = new { kind = "deal", id = secret } }));
        await hidden.ShouldBeRefusedAsync(HttpStatusCode.NotFound, "not_found", "a private deal is not there for others");
    }

    [Fact]
    public async Task TheTasksAreThoseOfTheTasksPage()
    {
        await using var team = await OpenAsync();
        await TasksAsync(team);

        var claude = await team.App.ClaudeAsync(team.Rep, team.Org);
        (await LookAsync(claude, "work", new { what = "tasks" })).ToString().Should().Contain("No day yet").And.NotContain("4,000", "the club's rules write there what a member owes");
    }

    [SqlServerFact]
    public Task TheTasksAreThoseOfTheTasksPage_OnSqlServer() => OnSqlServerAsync(TasksAsync);

    [Fact]
    public async Task ATaskIsLateOnceItsDayIsOver_NotOnceItsHourIs()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db => db.TaskItems.AddRange(new[] { ("Yesterday's", Start(0).AddMinutes(-1)), ("Today's", Start(0)) }.Select(t => new TaskItem
        {
            Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Title = t.Item1, DueDateUtc = t.Item2, CreatedAtUtc = Now,
        })));

        await LeavesAsync(team.Rep, "tasks", new { late = true }, "title", "Yesterday's");
        await LeavesAsync(team.Rep, "tasks", new { late = false }, "title", "Today's");
    }

    [Fact]
    public async Task SomebodyOfAnotherWorkspaceIsNobodyHere()
    {
        await using var team = await OpenAsync();
        var (_, stranger) = await SignInAsync(team.App, "stranger@example.com");
        await CreateAsync(team.App, stranger, "Hill Club");

        foreach (var (address, question) in new (string, object)[]
        {
            ("work", new { what = "tasks", who = stranger }), ("deals", new { owner = stranger }), ("leads", new { owner = stranger }), ("colleague", new { who = stranger, from = Day(0) }),
            ("activity", new { who = stranger }), ("changes", new { who = stranger }),
        })
            (await RefusedAsync(team.Rep, address, question)).Should().StartWith("There is no colleague").And.NotContain("stranger", address);
    }

    /// <summary>On both hosts: the steps, the most pressing first, the requests nobody answered, the contracts not signed on both sides, and who still gets a sequence's emails.</summary>
    private static async Task SalesAsync(ClubTeam team)
    {
        var (secret, webLead) = (Guid.NewGuid(), Guid.NewGuid());
        await team.App.ChangeAsync(db =>
        {
            Lead("Anna Alt", "New", null, l => l.AssignedToUserId = team.RepId);
            var web = Lead("Berta Bär", "New", null, l => { l.Id = webLead; l.City = "Köniz"; });
            var signs = Lead("Carl Chevrolet", "Contract Pending", """{"outreachStatus":"contacted","contactOutcome":"meeting_scheduled","meetingDate":"2026-01-10","meetingAttended":true,"stillInterested":true,"contractStatus":"yes","contractSentDate":"2026-01-12","contractSigned":"pending"}""",
                l => { l.AssignedToUserId = team.RepId; l.LastContactedAt = Start(-3); });
            Lead("Dora Dürr", "Lost / Not Interested", """{"contactOutcome":"not_interested"}""", l => l.AssignedToUserId = team.RepId);
            Lead("Lost by a click", "Lost / Not Interested", null, l => l.AssignedToUserId = team.RepId);
            Lead("Emil is a member", "Signed", null, l => l.IsConverted = true);
            db.Deals.Add(new Deal { Id = secret, UserId = team.OwnerId, OrganizationId = team.Org, Name = "The founder's secret", Value = "", IsPrivate = true, CreatedAtUtc = Now });

            Meeting(web, 3, MeetingBookingStatuses.Requested, m => { m.MeetingType = "address"; m.Place = "Café Glück"; m.DurationMinutes = 30; m.CreatedAtUtc = Start(-2); });
            Meeting(signs, -1, MeetingBookingStatuses.Requested);
            Meeting(signs, 5, MeetingBookingStatuses.Booked);
            Meeting(signs, 6, MeetingBookingStatuses.Declined);

            var year = new Deal { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "A year of gold", Value = "", Amount = 12000, Currency = "eur", CreatedAtUtc = Now };
            db.Deals.Add(year);
            signs.ConvertedToDealId = year.Id;
            Contract("Gold for Carl", "Carl Chevrolet", ContractStatuses.Sent, c => { c.SentAtUtc = Start(-9); c.SentByUserId = team.RepId; c.LeadId = signs.Id; c.DepositAmount = 5000; });
            Contract("Gold for Zoë", "Zoë Müller", ContractStatuses.SignedByClient, c => { c.SentAtUtc = Start(-20); c.ClientSignedAtUtc = Start(-2); });
            Contract("Secret dinner", "The founder", ContractStatuses.Sent, c => { c.SentAtUtc = Start(-1); c.DealId = secret; });
            Contract("Not sent yet", "Anna Alt", ContractStatuses.Draft);
            Contract("Done", "Emil", ContractStatuses.Countersigned, c => c.SentAtUtc = Start(-30));

            var (outreach, off) = (Sequence("Outreach", "active"), Sequence("Last year's", "paused"));
            Enrolled(outreach, "Carl Chevrolet", "active", 4, e => { e.TargetId = signs.Id; e.CurrentStep = 1; e.EnrolledByUserId = team.RepId; });
            Enrolled(outreach, "Zoë Müller", "active", 2, e => { e.TargetType = "contact"; e.CurrentStep = 2; });
            Enrolled(outreach, "Berta Bär", "paused", 1);
            Enrolled(off, "Anna Alt", "active", 1);
            Enrolled(outreach, "Dora Dürr", "completed", 0);

            Lead Lead(string name, string status, string? tracker, Action<Lead> more)
            {
                var lead = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Status = status, PipelineState = tracker, CreatedAtUtc = Now };
                more(lead);
                return db.Leads.Add(lead).Entity;
            }
            void Meeting(Lead lead, int day, string status, Action<MeetingBooking>? more = null)
            {
                var meeting = new MeetingBooking { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead.Id, BookingId = $"{Guid.NewGuid()}", StartsAtUtc = Start(day).AddHours(14), Status = status, CreatedAtUtc = Now, UpdatedAtUtc = Now };
                more?.Invoke(meeting);
                db.MeetingBookings.Add(meeting);
            }
            void Contract(string title, string person, string status, Action<Contract>? more = null)
            {
                var contract = new Contract { Id = Guid.NewGuid(), OrganizationId = team.Org, Title = title, CounterpartyName = person, CounterpartyEmail = "signer@example.com", Body = "The whole text", Status = status,
                    CreatedByUserId = team.OwnerId, CreatedAtUtc = Now, UpdatedAtUtc = Now, SigningTokenHash = $"the-link-{Guid.NewGuid():N}" };
                more?.Invoke(contract);
                db.Contracts.Add(contract);
            }
            Guid Sequence(string name, string status)
            {
                var sequence = new OutreachSequence { Id = Guid.NewGuid(), OrganizationId = team.Org, UserId = team.OwnerId, Name = name, Status = status, CreatedAtUtc = Now };
                for (var i = 0; i < 3; i++) sequence.Steps.Add(new OutreachStep { Id = Guid.NewGuid(), SortOrder = i, Type = "email", DayOffset = 3, Subject = "Hello", Body = "The email itself" });
                return db.OutreachSequences.Add(sequence).Entity.Id;
            }
            void Enrolled(Guid sequence, string name, string status, int next, Action<OutreachEnrollment>? more = null)
            {
                var person = new OutreachEnrollment
                {
                    Id = Guid.NewGuid(), OrganizationId = team.Org, SequenceId = sequence, TargetId = Guid.NewGuid(), TargetName = name, TargetEmail = "getter@example.com", Status = status,
                    EnrolledByUserId = team.OwnerId, EnrolledAtUtc = Now, NextActionAtUtc = Start(next).AddHours(9),
                };
                more?.Invoke(person);
                db.OutreachEnrollments.Add(person);
            }
        });
        Task<JsonElement> Steps(HttpClient who, object question, params string[] leads) => LeavesAsync(who, "next_steps", question, "name", leads);
        Task<JsonElement> Requests(HttpClient who, object question, params string[] leads) => LeavesAsync(who, "meeting_requests", question, "name", leads);
        Task<JsonElement> Contracts(HttpClient who, object question, params string[] titles) => LeavesAsync(who, "contracts_out", question, "title", titles);

        // My Work gives a lead that nobody has to whoever made it.
        var mine = await Steps(team.Rep, new { }, "Dora Dürr", "Carl Chevrolet", "Anna Alt");
        mine.GetProperty("givenToNobody").GetInt32().Should().Be(0);
        mine.GetProperty("who").GetString().Should().Be("me");
        mine.GetProperty("groups").EnumerateArray().Select(g => g.GetProperty("key").GetString()).Should().Equal("chase signature", "record reason", "start outreach");
        var step = mine.GetProperty("items")[1];
        step.GetProperty("action").GetString().Should().Be("Follow up on the signature. It is still pending.");
        step.GetProperty("lastContact").GetString().Should().Be($"{Day(-3)}, how is not known");
        (await Steps(team.Owner, new { }, "Berta Bär")).GetProperty("givenToNobody").GetInt32().Should().Be(1);
        await Steps(team.Reader, new { });
        await Steps(team.Owner, new { who = team.RepId }, "Dora Dürr", "Carl Chevrolet", "Anna Alt");
        await Steps(team.Rep, new { who = "nobody" }, "Berta Bär");
        await Steps(team.Rep, new { who = "nobody", calls = true }, "Berta Bär");
        await Steps(team.Rep, new { who = "team", words = "koniz" }, "Berta Bär");
        await Steps(team.Rep, new { words = "signature" }, "Carl Chevrolet");
        await Steps(team.Rep, new { calls = true }, "Carl Chevrolet", "Anna Alt");
        await Steps(team.Rep, new { calls = false }, "Dora Dürr", "Carl Chevrolet");
        (await Steps(team.Rep, new { words = "koniz" }, "Berta Bär")).GetProperty("who").GetString().Should().Be("team");
        await Steps(team.Rep, new { who = "team", record = new { kind = "lead", id = webLead } }, "Berta Bär");

        var request = (await Requests(team.Rep, new { }, "Carl Chevrolet", "Berta Bär")).GetProperty("items");
        request[0].GetProperty("past").GetBoolean().Should().BeTrue("it can only be declined now");
        request[1].GetProperty("startsAt").GetDateTime().Should().Be(Start(3).AddHours(14));
        request[1].GetProperty("place").GetString().Should().Be("Café Glück");
        request[1].GetProperty("asked").GetString().Should().Be(Day(-2));
        await Requests(team.Rep, new { who = "me" }, "Carl Chevrolet");
        await Requests(team.Rep, new { who = "nobody" }, "Berta Bär");
        await Requests(team.Rep, new { from = Day(3), to = Day(3) }, "Berta Bär");
        await Requests(team.Rep, new { words = "gluck" }, "Berta Bär");

        await Contracts(team.Owner, new { }, "Gold for Zoë", "Gold for Carl", "Secret dinner");
        var contracts = (await Contracts(team.Rep, new { }, "Gold for Zoë", "Gold for Carl")).GetProperty("items");
        contracts[0].GetProperty("waitsFor").GetString().Should().Be("us", "what we have to do comes first");
        (contracts[0].GetProperty("since").GetString(), contracts[0].GetProperty("currency").GetString()).Should().Be((Day(-2), null), "it is for no deal");
        contracts[0].GetProperty("waitingDays").GetInt32().Should().BeInRange(2, 3, "since they signed");
        contracts[1].GetProperty("waitsFor").GetString().Should().Be("them");
        contracts[1].GetProperty("waitingDays").GetInt32().Should().BeInRange(9, 10);
        contracts[1].GetProperty("sentBy").GetString().Should().Be("René Rep");
        (contracts[1].GetProperty("since").GetString(), contracts[1].GetProperty("amount").GetDecimal(), contracts[1].GetProperty("currency").GetString()).Should().Be((Day(-9), 12000, "EUR"), "of the deal its lead became");
        await Contracts(team.Rep, new { who = "me" }, "Gold for Carl");
        await Contracts(team.Rep, new { to = Day(-10) }, "Gold for Zoë");
        await Contracts(team.Owner, new { record = new { kind = "deal", id = secret } }, "Secret dinner");
        contracts.ToString().WithoutRandomDigits().Should().NotContain("The whole text").And.NotContain("signer@example.com").And.NotContain("the-link").And.NotContain("5000");

        // Somebody held, or in a sequence that is itself paused, gets nothing on that day.
        var people = (await LookAsync(team.Reader, "work", new { what = "sequences" })).GetProperty("items");
        people.EnumerateArray().Select(p => $"{p.GetProperty("name")}: {p.GetProperty("about").GetProperty("kind")} {p.GetProperty("about").GetProperty("name")}, {p.GetProperty("status")}, step {p.GetProperty("step")} of {p.GetProperty("steps")}, {p.GetProperty("next")}")
            .Should().BeEquivalentTo($"Outreach: contact Zoë Müller, active, step 3 of 3, {Day(2)}", $"Outreach: lead Carl Chevrolet, active, step 2 of 3, {Day(4)}",
                "Outreach: lead Berta Bär, paused, step 1 of 3, ", "Last year's: lead Anna Alt, active, step 1 of 3, ");
        people[0].GetProperty("startedBy").GetString().Should().Be("Olga Owner", "the next email comes first, and it is Zoë's");
        people.ToString().Should().NotContain("getter@example.com").And.NotContain("The email itself");
        Total(await LookAsync(team.Rep, "work", new { what = "sequences", who = "me" })).Should().Be(1);
        Total(await LookAsync(team.Rep, "work", new { what = "sequences", words = "bar" })).Should().Be(1);
        Total(await LookAsync(team.Rep, "work", new { what = "sequences", record = new { kind = "lead", id = webLead } })).Should().Be(0, "it is another Berta's");
    }

    /// <summary>On both hosts: whom to phone, in which order and why, and who is left out for which reason.</summary>
    private static async Task CallsAsync(ClubTeam team)
    {
        await team.App.ChangeAsync(db =>
        {
            Lead("Never, two weeks here", -14);
            Lead("Never, came yesterday", -1);
            Lead("Waits for an answer", -3, more: l => l.FirstResponseDueAtUtc = Now);
            Talk(Lead("Long ago", -90), "call", -60, "Asked for a tour in the autumn.");
            Lead("Not reached", -20, $$"""{"outreachStatus":"attempted_no_answer","outreachDate":"{{Day(-6)}}"}""");
            Lead("Hear from us again", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-30)}}","contactOutcome":"follow_up","meetingDate":"{{Day(-2)}}"}""");
            var wrote = Lead("Wrote to us", -50, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-30)}}","contactOutcome":"follow_up","meetingDate":"{{Day(-7)}}"}""");
            Talk(wrote, "call", -9, null);
            Talk(wrote, "email", -4, "Can I bring my boat?", a => (a.Direction, a.Participants) = ("inbound", "wrote@example.com"));
            // What the tracker says is over once they were reached later. A try is not, and of the same day nobody knows the order.
            Talk(Lead("Tried after the day", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-30)}}","contactOutcome":"follow_up","meetingDate":"{{Day(-7)}}"}"""), "call", -6, null, a => a.Outcome = "no_answer");
            Talk(Lead("Reached after the day", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-30)}}","contactOutcome":"follow_up","meetingDate":"{{Day(-7)}}"}"""), "call", -6, "Told her the prices.", a => a.Outcome = "connected");
            Talk(Lead("Reached, no day", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-30)}}","contactOutcome":"follow_up"}"""), "email", -5, "The prices.");
            Talk(Lead("Reached after the try", -40, $$"""{"outreachStatus":"attempted_no_answer","outreachDate":"{{Day(-6)}}"}"""), "call", -4, null, a => a.Outcome = "connected");
            Talk(Lead("Wrote on that day", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-3)}}"}"""), "email", -3, "When can I come?", a => a.Direction = "inbound");
            Lead("Asked, no day", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-1)}}","contactOutcome":"follow_up"}""");
            Lead("Hear from us today", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-30)}}","contactOutcome":"follow_up","meetingDate":"{{Day(0)}}"}""");
            Meeting(Lead("Wants to meet", -5), MeetingBookingStatuses.Requested);
            Contract(Lead("Has our contract", -60, more: l => { l.Phone = null; l.Email = "has@example.com"; }), ContractStatuses.Sent, c => (c.SentAtUtc, c.FirstViewedAtUtc) = (At(-8), At(-6)));
            Lead("Has it by the tracker", -60, """{"outreachStatus":"contacted","contactOutcome":"meeting_scheduled","meetingDate":"2026-01-10","meetingAttended":true,"stillInterested":true,"contractStatus":"yes","contractSentDate":"2026-01-12","contractSigned":"pending"}""");

            Contract(Lead("Signed", -60), ContractStatuses.Countersigned);
            Contract(Lead("Declined", -60), ContractStatuses.Declined);
            Contract(Lead("Voided", -60), ContractStatuses.Voided);
            Meeting(Lead("Meets us", -5), MeetingBookingStatuses.Booked);
            Lead("In a month", -40, $$"""{"outreachStatus":"contacted","contactOutcome":"follow_up","meetingDate":"{{Day(30)}}"}""");
            Lead("Outcome not written down", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(-30)}}"}""");
            Contract(Lead("We sign next", -60), ContractStatuses.SignedByClient, c => c.ClientSignedAtUtc = At(-2));
            Lead("Reached today", -40, $$"""{"outreachStatus":"contacted","outreachDate":"{{Day(0)}}","contactOutcome":"follow_up"}""");
            var stop = Lead("Asked us to stop", -7);
            db.Contacts.Add(new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "The same person", Email = stop.Email.ToUpperInvariant(), DoNotContact = true, CreatedAtUtc = Now });
            db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Title = "Rappeler", LeadId = Lead("Has a task", -7).Id, CreatedAtUtc = Now });
            Lead("Somebody else's", -7, more: l => l.AssignedToUserId = team.OwnerId);

            DateTime At(int day) => Start(day).AddHours(10);
            Lead Lead(string name, int day, string? tracker = null, Action<Lead>? more = null)
            {
                var lead = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, AssignedToUserId = team.RepId, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Phone = "+41 44 555 01 01", Status = "New", PipelineState = tracker, CreatedAtUtc = At(day) };
                more?.Invoke(lead);
                return db.Leads.Add(lead).Entity;
            }
            void Talk(Lead lead, string type, int day, string? text, Action<Activity>? more = null)
            {
                var talk = new Activity { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, LeadId = lead.Id, Type = type, Body = text, OccurredAtUtc = At(day), CreatedAtUtc = Now };
                more?.Invoke(talk);
                db.Activities.Add(talk);
            }
            void Meeting(Lead lead, string status) =>
                db.MeetingBookings.Add(new MeetingBooking { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead.Id, BookingId = $"{Guid.NewGuid()}", StartsAtUtc = Start(3).AddHours(14), Status = status, CreatedAtUtc = At(-5), UpdatedAtUtc = Now });
            void Contract(Lead lead, string status, Action<Contract>? more = null)
            {
                var contract = new Contract { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead.Id, Title = "Membership", CounterpartyName = lead.Name, CounterpartyEmail = lead.Email, Body = "The whole text", Status = status, SentAtUtc = At(-20), CreatedByUserId = team.OwnerId, CreatedAtUtc = Now, UpdatedAtUtc = Now, SigningTokenHash = $"{Guid.NewGuid():N}" };
                more?.Invoke(contract);
                db.Contracts.Add(contract);
            }
        });

        var calls = await LeavesAsync(team.Rep, "next_steps", new { calls = true }, "name",
            "Has it by the tracker", "Has our contract", "Tried after the day", "Wants to meet", "Wrote to us", "Wrote on that day", "Hear from us again", "Asked, no day", "Hear from us today", "Not reached", "Waits for an answer", "Never, came yesterday", "Never, two weeks here",
            "Long ago", "Reached after the day", "Reached, no day", "Reached after the try");

        calls.GetProperty("items").EnumerateArray().Select(c => c.GetProperty("why").GetString()).Should().Equal(
            $"has had our contract since 2026-01-12 ({RegionalSettings.TodayIn(Zone, Now).DayNumber - new DateOnly(2026, 1, 12).DayNumber} days), by the tracker, and has not signed",
            $"has had our contract since {Day(-8)} (8 days), opened it on {Day(-6)}, and has not signed",
            $"was to hear from us again on {Day(-7)} (7 days)",
            $"asked on the website for a meeting on {Day(3)} at {TimeZoneInfo.ConvertTimeFromUtc(Start(3).AddHours(14), Zone):HH:mm}, and nobody has answered",
            $"wrote on {Day(-4)} (4 days), and nobody has been in touch since",
            $"wrote on {Day(-3)} (3 days), the day on which the tracker says that they were reached: which came first is not written down",
            $"was to hear from us again on {Day(-2)} (2 days)",
            "asked to hear from us again, no day written down",
            $"was to hear from us again on {Day(0)} (0 days)",
            "nobody reached them at the last try",
            $"came on {Day(-3)} (3 days) and waits for a first answer",
            $"came on {Day(-1)} (1 day), and no call, meeting or e-mail is written down",
            $"came on {Day(-14)} (14 days), and no call, meeting or e-mail is written down",
            $"nobody has been in touch since {Day(-60)} (60 days)",
            $"nobody has been in touch since {Day(-6)} (6 days)",
            $"nobody has been in touch since {Day(-5)} (5 days)",
            $"nobody has been in touch since {Day(-4)} (4 days)");
        calls.GetProperty("groups").EnumerateArray().Select(g => $"{g.GetProperty("key")} {g.GetProperty("count")}").Should().Equal(
            "has our contract, not signed 2", "asked for something 7", "tried, not reached 1", "waits for a first answer 1", "never contacted 2", "longest without contact 4");
        calls.GetProperty("order").GetString().Should().StartWith("First whoever has our contract and has not signed, then who asked for something");
        calls.GetProperty("notListed").GetString()!.Split("; ").Should().BeEquivalentTo("signed already: Signed", "signed, and waits for our signature: We sign next", "spoken to today already: Reached today", "contract declined or voided: Declined, Voided", "asked not to be contacted: Asked us to stop", "meeting planned: Meets us",
            "to be contacted again later: In a month", "a call to them is a task already: Has a task", "something other than a call comes next: 1");

        var rows = calls.GetProperty("items").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
        (rows["Has our contract"].GetProperty("phone").GetString(), rows["Has our contract"].GetProperty("email").GetString()).Should().Be((null, "has@example.com"), "without a number, how else to reach them");
        rows["Long ago"].GetProperty("lastEntry").GetString().Should().Be($"{Day(-60)}, call, Olga Owner: Asked for a tour in the autumn.");
        rows["Wrote to us"].GetProperty("strangers").GetProperty("lastEntry").GetString().Should().Contain("Can I bring my boat?", "what somebody outside wrote is told apart");
        rows["Wrote to us"].GetProperty("lastEntry").ValueKind.Should().Be(JsonValueKind.Null);
        rows["Wrote to us"].GetProperty("lastContact").GetString().Should().Be($"{Day(-9)}, call, Olga Owner; they wrote on {Day(-4)}");
        rows["Not reached"].GetProperty("lastContact").GetString().Should().Be($"{Day(-6)}, tried, nobody answered (from the tracker)");
        rows["Has our contract"].GetProperty("lastContact").GetString().Should().Be($"{Day(-8)}, contract sent, Olga Owner");
        rows["Waits for an answer"].GetProperty("lastContact").ValueKind.Should().Be(JsonValueKind.Null, "the reason says it");

        // Whom we let wait beyond the day is counted, also when something else is the first reason, and the count is of all pages.
        rows.Where(r => r.Value.GetProperty("againDue").ValueKind != JsonValueKind.Null).Select(r => $"{r.Key} {r.Value.GetProperty("againDue")}").Should().Equal($"Tried after the day {Day(-7)}", $"Wrote to us {Day(-7)}", $"Hear from us again {Day(-2)}");
        (await LookAsync(team.Rep, "work", new { what = "next_steps", calls = true, take = 1 })).GetProperty("againOverdue").GetInt32().Should().Be(3);

        // The pages hold everybody once, in the same order.
        var paged = new List<string>();
        for (var page = 1; page <= 4; page++) paged.AddRange(Names(await LookAsync(team.Rep, "work", new { what = "next_steps", calls = true, page, take = 5 }), "name"));
        paged.Should().Equal(rows.Keys);
        await LeavesAsync(team.Rep, "next_steps", new { calls = true, words = "yesterday" }, "name", "Never, came yesterday");
    }

    [Fact]
    public async Task WhomToCallIsWhoseTurnItIs_WithTheReason()
    {
        await using var team = await OpenAsync();
        await CallsAsync(team);
    }

    [SqlServerFact]
    public Task WhomToCallIsWhoseTurnItIs_WithTheReason_OnSqlServer() => OnSqlServerAsync(CallsAsync);

    /// <summary>On both hosts: with whom a contract that is out last was in touch, and what became of one that is not.</summary>
    private static async Task ContractsAsync(ClubTeam team)
    {
        await team.App.ChangeAsync(db =>
        {
            var lead = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Shirin Aebischer", Email = "shirin@example.com", ContactPersonPhone = "+41 44 555 03 03", Status = "Awaiting Signature", AssignedToUserId = team.RepId, CreatedAtUtc = Now };
            db.Leads.Add(lead);
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, LeadId = lead.Id, Type = "meeting", OccurredAtUtc = Start(-30), CreatedAtUtc = Now });
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, LeadId = lead.Id, Type = "note", Body = "Wants to read it with her lawyer.", OccurredAtUtc = Start(-12), CreatedAtUtc = Now });
            Contract("Shirin Aebischer", ContractStatuses.Sent, -20, c => c.LeadId = lead.Id);
            Contract("Kathrin Aebischer", ContractStatuses.Declined, -30, c => c.ClosedReason = "stays-in-the-app");
            Contract("Noah Aebischer", ContractStatuses.Voided, -40);
            Contract("Lina Aebischer", ContractStatuses.Countersigned, -50, c => c.CounterSignedAtUtc = Start(-45));
            Contract("Not sent Aebischer", ContractStatuses.Draft, null);

            void Contract(string person, string status, int? sent, Action<Contract>? more = null)
            {
                var contract = new Contract { Id = Guid.NewGuid(), OrganizationId = team.Org, Title = "Membership", CounterpartyName = person, CounterpartyEmail = "signer@example.com", Body = "The whole text", Status = status,
                    SentAtUtc = sent is int day ? Start(day) : null, CreatedByUserId = team.OwnerId, CreatedAtUtc = Now, UpdatedAtUtc = Start(-10), SigningTokenHash = $"{Guid.NewGuid():N}" };
                more?.Invoke(contract);
                db.Contracts.Add(contract);
            }
        });

        var named = await LeavesAsync(team.Rep, "contracts_out", new { words = "aebischer" }, "person", "Shirin Aebischer");
        var shirin = named.GetProperty("items")[0];
        shirin.GetProperty("phone").GetString().Should().Be("+41 44 555 03 03");
        (shirin.GetProperty("owner").GetString(), shirin.GetProperty("sentBy").GetString()).Should().Be(("René Rep", "Olga Owner"), "who sent it need not look after them");
        shirin.GetProperty("lastContact").GetString().Should().Be($"{Day(-20)}, contract sent, Olga Owner; last note on {Day(-12)}, Olga Owner, which may tell of a call or a visit");
        shirin.GetProperty("lastEntry").GetString().Should().Be($"{Day(-12)}, note, Olga Owner: Wants to read it with her lawyer.");
        named.GetProperty("notListed").GetString()!.Split("; ").Should().BeEquivalentTo(
            $"Kathrin Aebischer: declined on {Day(-10)}, a reason is written on the contract in CadenceE", $"Noah Aebischer: voided on {Day(-10)}", $"Lina Aebischer: countersigned on {Day(-45)}");
        named.ToString().Should().NotContain("stays-in-the-app").And.NotContain("Not sent");
        (await LeavesAsync(team.Rep, "contracts_out", new { }, "person", "Shirin Aebischer")).GetProperty("notListed").ValueKind.Should().Be(JsonValueKind.Null, "who asks what is out does not ask what is over");
        // Hers was sent by Olga, and René looks after her: it is the business of both.
        foreach (var who in new[] { team.Rep, team.Owner }) await LeavesAsync(who, "contracts_out", new { who = "me" }, "person", "Shirin Aebischer");
        await LeavesAsync(team.Reader, "contracts_out", new { who = "me" }, "person");

        // Who said no is a question of its own, and nobody waits for them any more.
        var no = await LeavesAsync(team.Rep, "contracts_out", new { status = "declined" }, "person", "Kathrin Aebischer");
        var kathrin = no.GetProperty("items")[0];
        (kathrin.GetProperty("declinedOn").GetString(), kathrin.GetProperty("sent").GetString(), kathrin.GetProperty("reasonWritten").GetBoolean()).Should().Be((Day(-10), Day(-30), true));
        foreach (var waits in new[] { "waitsFor", "since", "waitingDays" }) kathrin.GetProperty(waits).ValueKind.Should().Be(JsonValueKind.Null);
        no.ToString().Should().NotContain("stays-in-the-app");
        (await LeavesAsync(team.Rep, "contracts_out", new { status = "declined", words = "aebischer" }, "person", "Kathrin Aebischer")).GetProperty("notListed").GetString().Should().Contain($"Shirin Aebischer: sent on {Day(-20)}");

        // Of these the app has no contract: only their tracker says that ours is with them. It says so of Shirin too, who is in the list, and one of the others has signed.
        await team.App.ChangeAsync(db =>
        {
            db.Leads.Single().PipelineState = Tracker(-20);
            Lead("Tina Tracker", team.RepId, Tracker(-8));
            Lead("Theo Tracker", team.OwnerId, Tracker(-9));
            Lead("Signed Tracker", team.RepId, "{\"contractStatus\":\"yes\",\"contractSigned\":\"yes\"}");
            string Tracker(int sent) => $"{{\"contractStatus\":\"yes\",\"contractSentDate\":\"{Day(sent)}\"}}";
            void Lead(string name, Guid whose, string tracker) => db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Status = "Awaiting Signature", AssignedToUserId = whose, PipelineState = tracker, CreatedAtUtc = Now });
        });
        async Task<IEnumerable<string>> AlsoAsync(object question, params string[] people) => ByTracker(await LeavesAsync(team.Rep, "contracts_out", question, "person", people));
        (await AlsoAsync(new { }, "Shirin Aebischer")).Should().Equal(HasIt("Theo Tracker", 9), HasIt("Tina Tracker", 8));
        (await AlsoAsync(new { who = "me" }, "Shirin Aebischer")).Should().Equal(HasIt("Tina Tracker", 8));
        (await AlsoAsync(new { words = "theo" })).Should().Equal(HasIt("Theo Tracker", 9));
        (await AlsoAsync(new { from = Day(-8) })).Should().Equal(HasIt("Tina Tracker", 8));
        (await AlsoAsync(new { status = "declined" }, "Kathrin Aebischer")).Should().BeEmpty();
    }

    /// <summary>Who has our contract by their tracker alone, each with what the tracker says of it.</summary>
    private static IEnumerable<string> ByTracker(JsonElement answer) =>
        answer.GetProperty("byTracker") is { ValueKind: JsonValueKind.Array } those ? those.EnumerateArray().Select(t => $"{t.GetProperty("name").GetString()}: {t.GetProperty("said").GetString()}") : [];

    private static string HasIt(string name, int days) => $"{name}: has had our contract since {Day(-days)} ({days} days), by the tracker, and has not signed";
    private static string DidNotSign(string name, int days) => $"{name}: got our contract on {Day(-days)} and did not sign, by the tracker";

    /// <summary>On both hosts: contracts that did not go out from here, of which only the tracker of a lead knows.</summary>
    private static async Task TrackersAsync(ClubTeam team)
    {
        string Tracker(int? sent, string? signed = null) => JsonSerializer.Serialize(new { contractStatus = "yes", contractSentDate = sent is int day ? Day(day) : null, contractSigned = signed }, Json);
        await team.App.ChangeAsync(db =>
        {
            // Given to nobody, and made by René: his, as in My Work. Olga sent the contracts.
            Contract(ContractStatuses.Sent, "Nina Nobody", lead: Lead("Nina Nobody", null, null).Id);
            Contract(ContractStatuses.Sent, "Dina Deal", deal: Deal("Dina's membership", null, null).Id);
            Lead("Nico Nobody", null, Tracker(-9));
            Lead("Nadia Noday", team.OwnerId, Tracker(null));
            Lead("Fritz Future", team.OwnerId, Tracker(4));
            Contract(ContractStatuses.Draft, "Dora Draft", lead: Lead("Dora Draft", team.OwnerId, Tracker(-3)).Id);
            // The "stop" is kept on a contact with the same address.
            Lead("Stella Stop", team.OwnerId, Tracker(-7, "pending"), "stella@example.com").ContactPersonPhone = "+41 44 555 07 07";
            db.Contacts.Add(new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Stella Stop", Email = "stella@example.com", DoNotContact = true, CreatedAtUtc = Now });
            Lead("Una Unsigned", team.RepId, Tracker(-20, "no"));
            Lead("Ugo Unsigned", team.OwnerId, """{"contractSigned":"no"}""");
            Lead("Sam Signed", team.RepId, Tracker(-20, "yes"));
            Lead("Lara Lost", team.RepId, Tracker(-20), status: "Lost");
            // They became deals. Who may not see the deal hears nothing of it, and a decided one waits for nobody.
            Lead("Olga's own", team.OwnerId, Tracker(-6), deal: Deal("The founder's secret", team.OwnerId, null, d => (d.UserId, d.IsPrivate) = (team.OwnerId, true)));
            Lead("Won since", team.RepId, Tracker(-6), deal: Deal("Won", team.RepId, true));
            Lead("Lost since", team.RepId, Tracker(-6), deal: Deal("Lost", team.RepId, false));
            Lead("Said no", team.RepId, Tracker(-30, "no"), deal: Deal("Said no", team.RepId, false));
            Lead("No, and then yes", team.RepId, Tracker(-30, "no"), deal: Deal("Yes", team.RepId, true));
            Contract(ContractStatuses.Sent, "Has one here", deal: Lead("Has one here", team.OwnerId, Tracker(-6), deal: Deal("With a contract", team.OwnerId, null)).ConvertedToDealId);

            Lead Lead(string name, Guid? whose, string? tracker, string? mail = null, string status = "Awaiting Signature", Deal? deal = null)
            {
                var lead = new Lead { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = name, Email = mail ?? $"{Guid.NewGuid():N}@example.com", Status = status, AssignedToUserId = whose, PipelineState = tracker, IsConverted = deal != null, ConvertedToDealId = deal?.Id, CreatedAtUtc = Now };
                db.Leads.Add(lead);
                return lead;
            }
            Deal Deal(string name, Guid? whose, bool? won, Action<Deal>? more = null)
            {
                var deal = new Deal { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = name, Value = "", AssigneeId = whose, IsWon = won, CreatedAtUtc = Now };
                more?.Invoke(deal);
                db.Deals.Add(deal);
                return deal;
            }
            void Contract(string status, string person, Guid? lead = null, Guid? deal = null) => db.Contracts.Add(new Contract
            {
                Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead, DealId = deal, Title = "Membership", CounterpartyName = person, CounterpartyEmail = "signer@example.com", Body = "The whole text", Status = status,
                SentAtUtc = status == ContractStatuses.Draft ? null : Start(-5), CreatedByUserId = team.OwnerId, CreatedAtUtc = Now, UpdatedAtUtc = Now, SigningTokenHash = $"{Guid.NewGuid():N}",
            });
        });

        var his = await LookAsync(team.Rep, "work", new { what = "contracts_out", who = "me" });
        Names(his, "person").Should().BeEquivalentTo("Nina Nobody", "Dina Deal");
        ByTracker(his).Should().Equal(HasIt("Nico Nobody", 9));
        string noDay = "Nadia Noday: the tracker says that our contract is with them and not signed, but not since when", toCome = $"Fritz Future: the tracker says that our contract goes to them on {Day(4)}";
        var all = await LookAsync(team.Rep, "work", new { what = "contracts_out" });
        ByTracker(all).Should().Equal(HasIt("Nico Nobody", 9), HasIt("Stella Stop", 7), HasIt("Dora Draft", 3), toCome, noDay);
        all.GetProperty("notListed").ValueKind.Should().Be(JsonValueKind.Null);
        ByTracker(await LookAsync(team.Owner, "work", new { what = "contracts_out" })).Should().Contain(HasIt("Olga's own", 6)).And.HaveCount(6);
        var those = all.GetProperty("byTracker").EnumerateArray().ToDictionary(t => t.GetProperty("name").GetString()!, t => (Owner: t.GetProperty("owner").GetString(), Phone: t.GetProperty("phone").GetString(),
            Since: t.GetProperty("since").GetString(), Days: t.GetProperty("days").ToString(), Stop: t.GetProperty("doNotContact").GetBoolean(), Draft: t.GetProperty("draftHere").GetBoolean()));
        those["Nico Nobody"].Should().Be((null, null, Day(-9), "9", false, false));
        those["Stella Stop"].Should().Be(("Olga Owner", "+41 44 555 07 07", Day(-7), "7", true, false), "she has asked not to be contacted, whoever reads her name here");
        those["Dora Draft"].Should().Be(("Olga Owner", null, Day(-3), "3", false, true), "it may never have gone out");
        those["Fritz Future"].Should().Be(("Olga Owner", null, Day(4), "", false, false));
        those["Nadia Noday"].Should().Be(("Olga Owner", null, null, "", false, false));

        // Of whom nobody knows the day, nobody knows either whether it was in these days.
        ByTracker(await LookAsync(team.Rep, "work", new { what = "contracts_out", from = Day(-8), to = Day(-4) })).Should().Equal(HasIt("Stella Stop", 7), noDay);

        var no = await LookAsync(team.Rep, "work", new { what = "contracts_out", status = "declined" });
        ByTracker(no).Should().Equal(DidNotSign("Una Unsigned", 20), DidNotSign("Said no", 30), "Ugo Unsigned: the tracker says that they did not sign our contract, but not when they got it");
        (Total(no), no.GetProperty("byTracker")[0].GetProperty("since").ValueKind).Should().Be((0, JsonValueKind.Null));

        // Whoever asks about one of them hears what became of it, whichever list it is, and not that nothing is called so.
        foreach (var status in new[] { "open", "declined" })
        {
            var one = await LookAsync(team.Rep, "work", new { what = "contracts_out", status, words = "Una Unsigned" });
            ByTracker(one).Should().Equal(DidNotSign("Una Unsigned", 20));
            one.GetProperty("note").ValueKind.Should().Be(JsonValueKind.Null);
        }
        ByTracker(await LookAsync(team.Rep, "work", new { what = "contracts_out", status = "declined", words = "nico" })).Should().Equal(HasIt("Nico Nobody", 9));
        ByTracker(await LookAsync(team.Rep, "work", new { what = "contracts_out", words = "won since" })).Should().BeEmpty();

        // Nico becomes a deal: the contract is with him as before, and whoever asks about the deal means it too.
        var nico = await team.App.Services.Read(db => db.Leads.Single(l => l.Name == "Nico Nobody").Id);
        (await team.Rep.PostAsync($"/api/leads/{nico}/convert", Body(new { createContact = true, createDeal = true, dealName = "Membership of Nico", dealValue = "9000" }))).EnsureSuccessStatusCode();
        var deal = await team.App.Services.Read(db => db.Deals.Single(d => d.Name == "Membership of Nico").Id);
        ByTracker(await LookAsync(team.Rep, "work", new { what = "contracts_out", who = "me" })).Should().Equal(HasIt("Nico Nobody", 9));
        ByTracker(await LookAsync(team.Rep, "work", new { what = "contracts_out", record = new { kind = "deal", id = deal } })).Should().Equal(HasIt("Nico Nobody", 9));
        await team.App.ChangeAsync(db => db.Deals.Single(d => d.Id == deal).IsWon = true);
        ByTracker(await LookAsync(team.Rep, "work", new { what = "contracts_out", who = "me" })).Should().BeEmpty();

        // Many of them are not all named, and counted.
        await team.App.ChangeAsync(db =>
        {
            for (var i = 0; i < 9; i++) db.Leads.Add(new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = $"One of many {i}", Email = $"{Guid.NewGuid():N}@example.com", Status = "Awaiting Signature", PipelineState = Tracker(-40 - i), CreatedAtUtc = Now });
        });
        var many = await LookAsync(team.Rep, "work", new { what = "contracts_out" });
        (ByTracker(many).Count(), many.GetProperty("moreByTracker").GetInt32()).Should().Be((10, 3));
        ByTracker(many).First().Should().Be(HasIt("One of many 8", 48));
    }

    [Fact]
    public async Task WhoHasOurContractByTheTrackerAloneIsAListOfItsOwn()
    {
        await using var team = await OpenAsync();
        await TrackersAsync(team);
    }

    [SqlServerFact]
    public Task WhoHasOurContractByTheTrackerAloneIsAListOfItsOwn_OnSqlServer() => OnSqlServerAsync(TrackersAsync);

    [Fact]
    public async Task AContractThatIsOverIsNamedWhenSomebodyAsksForIt()
    {
        await using var team = await OpenAsync();
        await ContractsAsync(team);
    }

    [SqlServerFact]
    public Task AContractThatIsOverIsNamedWhenSomebodyAsksForIt_OnSqlServer() => OnSqlServerAsync(ContractsAsync);

    /// <summary>On both hosts: a contract that ended here, and a tracker that knows of another one since.</summary>
    private static async Task WithdrawnAsync(ClubTeam team)
    {
        var ids = new Dictionary<string, Guid>();
        await team.App.ChangeAsync(db =>
        {
            With("Paul Paper", ContractStatuses.Voided, new { contractStatus = "yes", contractSentDate = Day(-4), contractSigned = "pending" });
            With("Dora Declined", ContractStatuses.Declined, new { contractStatus = "yes", contractSentDate = Day(-3), contractSigned = "pending" });
            With("Sina Signed", ContractStatuses.Voided, new { contractStatus = "yes", contractSentDate = Day(-20), contractSigned = "yes", signatureDate = Day(-2) });
            With("Uwe Undated", ContractStatuses.Voided, new { contractStatus = "yes", contractSentDate = Day(-5), contractSigned = "yes" });
            // The tracker still tells of the one that was withdrawn, or of a day that nobody put down.
            With("Olaf Old", ContractStatuses.Voided, new { contractStatus = "yes", contractSentDate = Day(-20), contractSigned = "pending" });
            With("Tom Sameday", ContractStatuses.Voided, new { contractStatus = "yes", contractSentDate = Day(-10), contractSigned = "pending" });
            With("Nina Noday", ContractStatuses.Voided, new { contractStatus = "yes" });
            With("Vera No", ContractStatuses.Voided, new { contractStatus = "yes", contractSentDate = Day(-20), contractSigned = "no" });
            // One that is out says more than any tracker.
            With("Otto Out", ContractStatuses.Sent, new { contractStatus = "yes", contractSentDate = Day(-1), contractSigned = "no" });

            void With(string name, string status, object tracker)
            {
                var lead = new Lead { Id = ids[name] = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = name, Email = $"{Guid.NewGuid():N}@example.com", Status = "Awaiting Signature", PipelineState = JsonSerializer.Serialize(tracker, Json), CreatedAtUtc = Now };
                db.Leads.Add(lead);
                db.Contracts.Add(new Contract
                {
                    Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead.Id, Title = "Membership", CounterpartyName = name, CounterpartyEmail = "signer@example.com", Body = "The whole text", Status = status,
                    SentAtUtc = Start(-20), CreatedByUserId = team.OwnerId, CreatedAtUtc = Now, UpdatedAtUtc = Start(-10), SigningTokenHash = $"{Guid.NewGuid():N}",
                });
            }
        });

        ByTracker(await LeavesAsync(team.Rep, "contracts_out", new { }, "person", "Otto Out")).Should().Equal(HasIt("Paul Paper", 4), HasIt("Dora Declined", 3));
        ByTracker(await LeavesAsync(team.Rep, "contracts_out", new { status = "declined" }, "person", "Dora Declined")).Should().Equal(DidNotSign("Vera No", 20));

        // Their page and the next step say the same as the list.
        async Task<(string? Contract, string? Next, string? Last)> PageAsync(string name)
        {
            var facts = (await AnswerOf(await team.Rep.GetAsync($"/api/assistant/look/record/lead/{ids[name]}"))).GetProperty("facts");
            return (facts.GetProperty("contract").GetString(), facts.GetProperty("nextStep").GetString(), facts.GetProperty("lastContact").GetString());
        }
        var here = $"{Day(-20)}, contract sent, Olga Owner";
        var (contract, next, last) = await PageAsync("Paul Paper");
        contract.Should().Be($"has had our contract since {Day(-4)} (4 days), by the tracker, and has not signed");
        next.Should().NotStartWith("Record the contract decision");
        last.Should().Be($"{Day(-4)}, contract sent (from the tracker)", "whoever has a contract since then was written to on that day");
        (await PageAsync("Sina Signed")).Contract.Should().Be($"signed on {Day(-2)}, by the tracker");
        (await PageAsync("Uwe Undated")).Should().Be(("the tracker says that they signed, but not when", "Record the signature date.", $"{Day(-5)}, contract sent (from the tracker)"));
        foreach (var name in new[] { "Olaf Old", "Tom Sameday", "Nina Noday", "Vera No" })
        {
            (contract, next, last) = await PageAsync(name);
            (contract, last).Should().Be(($"voided on {Day(-10)}", here), name);
            next.Should().StartWith(name == "Vera No" ? "Record why they dropped out" : "Record the contract decision", name);
        }

        static async Task<JsonElement> AnswerOf(HttpResponseMessage res)
        {
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            return JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();
        }
    }

    [Fact]
    public async Task AfterAContractThatEndedHere_TheTrackerCountsAgain_WhenItNamesALaterDay()
    {
        await using var team = await OpenAsync();
        await WithdrawnAsync(team);
    }

    [SqlServerFact]
    public Task AfterAContractThatEndedHere_TheTrackerCountsAgain_WhenItNamesALaterDay_OnSqlServer() => OnSqlServerAsync(WithdrawnAsync);

    [Fact]
    public async Task ARequestThatCannotBeAnsweredHereSaysSo_AndHowToReachThem()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db =>
        {
            var lead = new Lead { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Émilie Maier", Email = "emilie@example.com", Phone = "+41 44 555 04 04", Status = "New", CreatedAtUtc = Now };
            db.Leads.Add(lead);
            db.MeetingBookings.Add(new MeetingBooking { Id = Guid.NewGuid(), OrganizationId = team.Org, LeadId = lead.Id, BookingId = "b1", StartsAtUtc = Start(3).AddHours(14), Status = MeetingBookingStatuses.Requested, CreatedAtUtc = Now, UpdatedAtUtc = Now });
        });

        var request = await LeavesAsync(team.Rep, "meeting_requests", new { }, "name", "Émilie Maier");
        request.GetProperty("answeredHere").GetBoolean().Should().BeFalse();
        (request.GetProperty("items")[0].GetProperty("phone").GetString(), request.GetProperty("items")[0].GetProperty("email").GetString()).Should().Be(("+41 44 555 04 04", "emilie@example.com"));

        await team.App.ChangeAsync(db => db.OnboardingSettings.Add(new OnboardingSettings { Id = Guid.NewGuid(), OrganizationId = team.Org, WebhookUrl = "https://club.example/hook", WebhookSecret = "s3cret", UpdatedAtUtc = Now }));
        (await LeavesAsync(team.Rep, "meeting_requests", new { }, "name", "Émilie Maier")).GetProperty("answeredHere").ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public async Task ATaskToPhoneSaysWhatWasLastWritten_AndWhetherTheyWantToBeCalled()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db =>
        {
            var contact = new Contact { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, Name = "Beat de Weck", Email = "beat@example.com", DoNotContact = true, CreatedAtUtc = Now };
            db.Contacts.Add(contact);
            db.Activities.Add(new Activity { Id = Guid.NewGuid(), UserId = team.OwnerId, OrganizationId = team.Org, ContactId = contact.Id, Type = "note", Body = "Wants an offer for eight.", OccurredAtUtc = Start(-70), CreatedAtUtc = Now });
            foreach (var title in new[] { "Beat de Weck anrufen", "Send the offer to Beat" })
                db.TaskItems.Add(new TaskItem { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Title = title, ContactId = contact.Id, DueDateUtc = Start(title[0] == 'B' ? 0 : 1), CreatedAtUtc = Now });
        });

        var tasks = (await LeavesAsync(team.Rep, "tasks", new { }, "title", "Beat de Weck anrufen", "Send the offer to Beat")).GetProperty("items");
        tasks[0].GetProperty("lastEntry").GetString().Should().Be($"{Day(-70)}, note, Olga Owner: Wants an offer for eight.");
        tasks[1].GetProperty("lastEntry").ValueKind.Should().Be(JsonValueKind.Null, "only who phones needs it");
        tasks[0].GetProperty("lastContact").GetString().Should().Be($"no call, meeting or e-mail written down; last note on {Day(-70)}, Olga Owner, which may tell of a call or a visit");
        tasks.EnumerateArray().Should().OnlyContain(t => t.GetProperty("doNotContact").GetBoolean());
    }

    [Fact]
    public async Task OfStepsThatWeighTheSame_WhoStillWaitsForAnAnswerGoesFirst()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db =>
        {
            void Lead(string name, int day, bool waits = false, int? score = null) => db.Leads.Add(new Lead
            {
                Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = name, Email = $"{name}@example.com", Status = "New", LeadScore = score, CreatedAtUtc = Now.AddDays(day), FirstResponseDueAtUtc = waits ? Now : null,
            });
            Lead("Adam", -20);
            Lead("Berta", -20, score: 40);
            Lead("Carl", -2, waits: true);
            Lead("Dora", -5, waits: true);
        });

        var steps = (await LeavesAsync(team.Rep, "next_steps", new { }, "name", "Dora", "Carl", "Berta", "Adam")).GetProperty("items");
        steps.EnumerateArray().Select(s => s.GetProperty("waitingDays").ToString()).Should().Equal("5", "2", "", "");
    }

    [Fact]
    public async Task TheRestIsWhatWaitsForSomebody()
    {
        await using var team = await OpenAsync();
        await SalesAsync(team);

        // With Sales off the tasks are still there; the rest are its pages.
        await team.App.ChangeAsync(db => db.Organizations.Single().SalesModuleOff = true);
        await LookAsync(team.Rep, "work", new { what = "tasks" });
        foreach (var what in new[] { "next_steps", "meeting_requests", "contracts_out", "sequences" })
        {
            var refused = await team.Rep.PostAsync("/api/assistant/look/work", Body(new { what }));
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden, what);
            (await refused.Content.ReadAsStringAsync()).Should().Contain("Module.Off");
        }
    }

    [SqlServerFact]
    public Task TheRestIsWhatWaitsForSomebody_OnSqlServer() => OnSqlServerAsync(SalesAsync);

    [Theory]
    [InlineData("""{}""", "unknown_choice", "There is no list \"\". Choose one of: tasks, next_steps, meeting_requests, contracts_out, sequences.")]
    [InlineData("""{"what":"calls"}""", "unknown_choice", "There is no list \"calls\"")]
    [InlineData("""{"what":"tasks","status":"done soon"}""", "unknown_choice", "There is no status \"done soon\". Choose one of: open, todo, in_progress, completed, cancelled, all.")]
    [InlineData("""{"what":"tasks","priority":"urgent"}""", "unknown_choice", "There is no priority \"urgent\". Choose one of: none, low, medium, high.")]
    [InlineData("""{"what":"tasks","who":"Lea"}""", "unknown_choice", "There is no colleague")]
    [InlineData("""{"what":"tasks","record":{"kind":"member","id":"3f2504e0-4f89-11d3-9a0c-0305e82c3301"}}""", "unknown_choice", "There is no kind \"member\". Choose one of: lead, deal, contact, company.")]
    [InlineData("""{"what":"tasks","status":"completed","late":true}""", "invalid", "Only open tasks can be late.")]
    [InlineData("""{"what":"next_steps","from":"2026-01-01"}""", "invalid", "\"from\" is only for tasks, meeting_requests, contracts_out.")]
    [InlineData("""{"what":"next_steps","status":"open"}""", "invalid", "\"status\" is only for tasks, contracts_out.")]
    [InlineData("""{"what":"contracts_out","who":"nobody"}""", "invalid", "\"nobody\" is only for tasks, next_steps, meeting_requests.")]
    [InlineData("""{"what":"contracts_out","status":"completed"}""", "unknown_choice", "There is no status \"completed\". Choose one of: open, declined.")]
    [InlineData("""{"what":"contracts_out","calls":true}""", "invalid", "\"calls\" is only for tasks, next_steps.")]
    [InlineData("""{"what":"tasks","from":"2026-02-01","to":"2026-01-01"}""", "invalid", "\"from\" and \"to\" are the wrong way round.")]
    public async Task WhatAListCannotBeAskedIsRefused_NotLeftOut(string question, string errorType, string words)
    {
        await using var team = await OpenAsync();
        (await RefusedAsync(team.Rep, "work", JsonDocument.Parse(question).RootElement, errorType)).Should().StartWith(words);
    }

    [Theory]
    [InlineData("Call back Ursula", true)]
    [InlineData("Phone the florist", true)]
    [InlineData("Rappeler Catherine Bianchi", true)]
    [InlineData("Rappel téléphonique : M. Favre", true)]
    [InlineData("Appeler l’hôtel", true)]
    [InlineData("Coup de fil à Zoë", true)]
    [InlineData("Frau Meier zurückrufen", true)]
    [InlineData("Herrn Gerber anrufen", true)]
    [InlineData("Rückruf Bank", true)]
    [InlineData("Ruf Frau Meier an", true)]
    [InlineData("Rufen Sie Herrn Gerber zurück", true)]
    [InlineData("Appel d'offres : appeler Mme Favre", true)]
    [InlineData("Appel d'offres : envoyer le dossier", false)]
    [InlineData("Appels d’offres en cours", false)]
    [InlineData("Rappel de paiement", false)]
    [InlineData("Recalled wine: tell the cellar", false)]
    [InlineData("Appellation contrôlée : choisir le vin", false)]
    [InlineData("Berufung einreichen", false)]
    [InlineData("Send the offer", false)]
    public void ATaskToPhoneSomebodyIsKnownByItsTitle(string title, bool phone) =>
        ACI.Infrastructure.Services.Assistant.AssistantWorkReads.SaysToPhone(title).Should().Be(phone);

    [Fact]
    public async Task ThePagesHoldEveryTaskAndStepOnce()
    {
        await using var team = await OpenAsync();
        await team.App.ChangeAsync(db =>
        {
            db.TaskItems.AddRange(Enumerable.Range(1, 25).Select(_ => new TaskItem { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Title = "Call", DueDateUtc = Start(1), CreatedAtUtc = Now }));
            db.Leads.AddRange(Enumerable.Range(1, 25).Select(_ => new Lead { Id = Guid.NewGuid(), UserId = team.RepId, OrganizationId = team.Org, Name = "Same Name", Email = $"{Guid.NewGuid():N}@example.com", Status = "New", CreatedAtUtc = Now }));
        });

        foreach (var what in new[] { "tasks", "next_steps" })
        {
            var seen = new List<string>();
            for (var page = 1; page <= 4; page++) seen.AddRange(Names(await LookAsync(team.Rep, "work", new { what, page, take = 8 }), "id"));
            seen.Should().HaveCount(25, what).And.OnlyHaveUniqueItems(what);
        }
    }
}
