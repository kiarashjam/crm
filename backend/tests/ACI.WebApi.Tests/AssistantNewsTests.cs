using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.LookWorld;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What Claude tells somebody has changed since they last looked: what others did and what came from
/// outside, the important things first, each record once, and nothing this person may not see.
/// </summary>
public class AssistantNewsTests
{
    private static async Task<JsonElement> NewsAsync(HttpClient person, string? since = null, int? take = null, string? until = null) =>
        await AnswerAsync(await person.PostAsync("/api/assistant/look/news", Body(new { since = since ?? Named(0), until, take })));

    /// <summary>One line for each thing told: "deal_won Villa: CHF 20,000 (sales_rep)".</summary>
    private static List<string> Told(JsonElement news) => Items(news).Select(i =>
        $"{i.GetProperty("what")} {i.GetProperty("title")}{(i.GetProperty("detail").GetString() is { } detail ? $": {detail}" : "")}{(i.GetProperty("who").GetString() is { } who ? $" ({who.Split('@')[0]})" : "")}").ToList();

    private static string Counts(JsonElement news, string which = "counts") =>
        news.GetProperty(which) is { ValueKind: JsonValueKind.Object } counts ? string.Join(", ", counts.EnumerateObject().Select(c => $"{c.Name} {c.Value}").Order()) : "";

    /// <summary>What somebody wrote, as it is passed on: "Call Nora: She rang back (owner)".</summary>
    private static List<string> Written(JsonElement news) => Items(news).Where(i => i.GetProperty("text").ValueKind == JsonValueKind.String)
        .Select(i => $"{i.GetProperty("title")}: {i.GetProperty("text")}{(i.GetProperty("who").GetString() is { } who ? $" ({who.Split('@')[0]})" : "")}").ToList();

    /// <summary>A pipeline with two steps and the one that wins.</summary>
    private static async Task<(Guid Pipeline, Guid First, Guid Second, Guid Won)> PipelineAsync(HttpClient owner)
    {
        var pipeline = await IdAsync(owner.PostAsync("/api/pipelines", Body(new { name = "Memberships" })));
        Task<Guid> StageAsync(string name, int order, bool isWon = false) =>
            IdAsync(owner.PostAsync("/api/dealstages", Body(new { pipelineId = pipeline, name, displayOrder = order, isWon })));
        return (pipeline, await StageAsync("Qualified", 1), await StageAsync("Proposal", 2), await StageAsync("Signed", 3, isWon: true));
    }

    [Fact]
    public async Task WhatOthersDidIsTold_WithWhoDidIt_AndMyOwnIsOnlyCounted()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var rep = await ColleagueAsync(app, owner, club, "sales_rep");
        var steps = await PipelineAsync(owner);
        async Task DealAsync(HttpClient person, string name, decimal amount, params object[] then)
        {
            var id = await IdAsync(person.PostAsync("/api/deals", Body(new { name, amount, currency = "CHF", pipelineId = steps.Pipeline, dealStageId = steps.First })));
            foreach (var change in then) await AnswerAsync(await person.PutAsync($"/api/deals/{id}", Body(change)));
        }
        await DealAsync(rep, "Villa", 20000, new { dealStageId = steps.Second }, new { dealStageId = steps.Won });
        await DealAsync(rep, "Loft", 900.5m, new { dealStageId = steps.Second });
        await DealAsync(rep, "Barn", 100, new { isWon = false, closedReason = "Too far away" });
        await DealAsync(owner, "My own", 5000, new { dealStageId = steps.Second });
        await AnswerAsync(await rep.PostAsync("/api/leads", Body(new { name = "Nora Weiss", email = "nora@example.com", status = "New", source = "Website" })));
        await AnswerAsync(await owner.PostAsync("/api/leads", Body(new { name = "Otto Own", email = "otto@example.com", status = "New" })));

        var news = await NewsAsync(owner);

        Told(news).Should().Equal(
            ["deal_lost Barn: CHF 100, Too far away (sales_rep)", "deal_moved Loft: from Qualified to Proposal (sales_rep)", "deal_won Villa: CHF 20,000 (sales_rep)", "new_lead Nora Weiss: Website (sales_rep)"],
            "the newest comes first, and a new lead after what became of the deals");
        Counts(news).Should().Be("deals_lost 1, deals_moved 2, deals_won 1, new_deals 4, new_leads 2");
        Counts(news, "mine").Should().Be("deals_moved 1, new_deals 1, new_leads 1", "that is why they are counted and not told");
        Items(news).Should().OnlyContain(i => !i.GetProperty("fromOutside").GetBoolean());
        Told(await NewsAsync(rep)).Should().BeEquivalentTo("new_lead Otto Own (owner)", "deal_moved My own: from Qualified to Proposal (owner)");
    }

    [Fact]
    public async Task WhatWasGivenToMeComesFirst_AndSomebodyElsesPrivateDealIsNeitherToldNorCounted()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var rep = await ColleagueAsync(app, owner, club, "sales_rep");
        var me = (await AnswerAsync(await rep.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        var steps = await PipelineAsync(owner);
        Task<Guid> DealAsync(string name) => IdAsync(owner.PostAsync("/api/deals", Body(new { name, amount = 700, currency = "CHF", pipelineId = steps.Pipeline, dealStageId = steps.First })));
        var (open, secret) = (await DealAsync("Open"), await DealAsync("Secret"));
        await AnswerAsync(await owner.PutAsync($"/api/deals/{secret}", Body(new { isPrivate = true, dealStageId = steps.Second })));
        await AnswerAsync(await owner.PutAsync($"/api/deals/{open}", Body(new { assigneeId = me })));
        var lead = await IdAsync(owner.PostAsync("/api/leads", Body(new { name = "Nora Weiss", email = "nora@example.com", status = "New", source = "Website" })));
        await AnswerAsync(await owner.PutAsync($"/api/leads/{lead}/assign", Body(new { assignedToUserId = me })));
        await AnswerAsync(await owner.PostAsync("/api/tasks", Body(new { title = "Call Nora", assigneeId = me, dueDateUtc = Day(3, 12) })));
        await AnswerAsync(await owner.PostAsync("/api/tasks", Body(new { title = "Not for me" })));

        var news = await NewsAsync(rep);

        Told(news).Should().Equal(
            $"task_given Call Nora: due {Said(3)} (owner)", "lead_given Nora Weiss: Website (owner)", "deal_given Open (owner)");
        Counts(news, "mine").Should().BeEmpty();
        Counts(news).Should().Be("deals_given 1, leads_given 1, new_deals 1, new_leads 1, tasks_given 1");
        Counts(await NewsAsync(owner)).Should().Be("deals_moved 1, new_deals 2, new_leads 1", "it is the owner's own deal");
    }

    [Fact]
    public async Task WhatCameFromOutsideSaysSo_AndAnAnsweredRequestIsNotToldAsWaiting()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var rep = await ColleagueAsync(app, owner, club, "sales_rep");
        var repId = (await AnswerAsync(await rep.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            foreach (var (name, status, decidedBy) in new[] { ("Asked", "requested", (Guid?)null), ("Answered", "booked", repId), ("Called off", "cancelled", null) })
            {
                var lead = new Lead { Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = name, Status = "New", CreatedAtUtc = Now };
                db.Leads.Add(lead);
                db.MeetingBookings.Add(new MeetingBooking
                {
                    Id = Guid.NewGuid(), OrganizationId = club, LeadId = lead.Id, BookingId = name, StartsAtUtc = Day(2, 10), DurationMinutes = 45, Status = status,
                    CreatedAtUtc = Now, UpdatedAtUtc = Now, DecidedAtUtc = decidedBy == null ? null : Now, DecidedByUserId = decidedBy,
                });
            }
            foreach (var (subject, isAnswer) in new[] { ("Re: Welcome", true), ("Out of office", false) })
            {
                var sent = new OutboundMessage
                {
                    Id = Guid.NewGuid(), OrganizationId = club, Source = OutboundSources.Composer, Status = OutboundStatuses.Sent, To = "carla@example.com", Subject = "Welcome", Body = "Hello",
                    CreatedAtUtc = Now, RepliedAtUtc = isAnswer ? Now : null,
                };
                var entry = new Activity { Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Type = "email", Subject = subject, Body = "I have three questions", CreatedAtUtc = Now };
                db.OutboundMessages.Add(sent);
                db.Activities.Add(entry);
                db.InboundEmails.Add(new InboundEmail
                {
                    Id = Guid.NewGuid(), OrganizationId = club, OutboundMessageId = sent.Id, ActivityId = entry.Id, FromAddress = "carla@example.com", Subject = subject, MatchedBy = "token", ReceivedAtUtc = Now,
                });
            }
        });

        var news = await NewsAsync(owner);

        var when = $"{Said(2)}, 10:00";
        Told(news).Should().BeEquivalentTo(
            $"meeting_answered Answered: {when}, confirmed (sales_rep)", $"meeting_answered Called off: {when}, cancelled", $"meeting_asked Asked: {when}, waiting for an answer",
            "customer_wrote carla@example.com: Re: Welcome", "new_lead Asked", "new_lead Answered", "new_lead Called off");
        Counts(news).Should().Be("customers_wrote 1, meetings_answered 2, meetings_asked 3, new_leads 3");
        Items(news).Should().OnlyContain(i => i.GetProperty("fromOutside").GetBoolean(), "strangers typed their names and what they write");
        Written(news).Should().Equal("carla@example.com: I have three questions");
        Told(await NewsAsync(rep)).Should().Contain("customer_wrote carla@example.com: Re: Welcome, an answer to owner@example.com", "it is not to them");

        await app.ChangeAsync(db => db.Organizations.Single(o => o.Id == club).SalesModuleOff = true);
        Told(await NewsAsync(owner)).Should().Equal("customer_wrote carla@example.com: Re: Welcome");
        await app.ChangeAsync(db => db.Activities.Single(a => a.Subject == "Re: Welcome").LeadId = db.Leads.First().Id);
        Told(await NewsAsync(owner)).Should().BeEmpty("it is on a lead now, and nobody sees those while Sales is off");
    }

    [Fact]
    public async Task TheClubsNews_ABookingMadeAndCancelledIsToldOnce_AndAnEventOnce()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var director = await ColleagueAsync(app, owner, club, "membership_director");
        var (anna, beat) = (await MemberAsync(owner, "Anna", Now.AddDays(10)), await MemberAsync(owner, "Beat"));
        var room = await SpaceAsync(owner, "Boardroom", 10, "Shared");
        async Task<Guid> BookedAsync(HttpClient person, Guid member) => (await AnswerAsync(await BookAsync(person, room, Day(1, 10), Day(1, 11), 2, member))).GetProperty("id").GetGuid();
        Task CancelAsync(HttpClient person, Guid booking) => person.PutAsync($"/api/reservations/{booking}", Body(new { status = "Cancelled" }));
        await BookedAsync(director, anna);
        await CancelAsync(director, await BookedAsync(owner, beat));
        await CancelAsync(owner, await BookedAsync(owner, beat));
        // A private event's hold on a room is no booking, neither while it stands nor once it is given back.
        var companyId = await IdAsync(owner.PostAsync("/api/companies", Body(new { name = "Acme" })));
        var party = await IdAsync(director.PostAsync("/api/private-events", Body(new { title = "Party", companyId, startAtUtc = Day(9, 18), endAtUtc = Day(9, 23), guestCount = 8, resourceIds = new[] { room } })));
        await AnswerAsync(await director.PostAsync($"/api/private-events/{party}/cancel", Body(new { reason = "It rains" })));
        var concert = await IdAsync(owner.PostAsync("/api/events", Body(new { name = "Concert", startAtUtc = Day(5, 18), endAtUtc = Day(5, 21), capacity = 1, status = "Published" })));
        foreach (var (person, member) in new[] { (director, anna), (director, beat) })
            await AnswerAsync(await person.PostAsync($"/api/events/{concert}/attendees", Body(new { memberId = member })));
        await AnswerAsync(await owner.PostAsync($"/api/events/{concert}/attendees", Body(new { memberName = "My guest", ticketTier = "Guest" })));
        var applicant = await IdAsync(owner.PostAsync("/api/applications", Body(new { firstName = "Carla", lastName = "Blanc", email = "carla@example.com", requestedTier = "Gold" })));
        await AnswerAsync(await director.PostAsync($"/api/applications/{applicant}/status", Body(new { status = "Waitlisted", reviewerNotes = "knows nobody" })));
        await AnswerAsync(await director.PostAsync("/api/renewals/stage", Body(new { memberId = anna, endsAtUtc = await EndAsync(owner, anna), stage = "lapsed", note = "moves away" })));

        var news = await NewsAsync(owner);

        var (tomorrow, evening) = ($"{Said(1)}, 10:00 to 11:00", $"{Said(5)}, 18:00");
        Told(news).Should().Equal(
            "member_not_renewing Anna Keller: will not renew (membership_director)", "application_decided Carla Blanc: Gold, waitlisted (membership_director)",
            $"event_signup Concert: 2 signed up for {evening}, 1 of them on the waiting list",
            $"booking_cancelled Beat Keller: Boardroom, {tomorrow}, 2 people, cancelled (membership_director)",
            $"new_booking Anna Keller: Boardroom, {tomorrow}, 2 people (membership_director)");
        Counts(news).Should().Be("applications_decided 1, bookings_cancelled 2, event_signups 3, members_not_renewing 1, new_applications 1, new_bookings 3");
        Counts(news, "mine").Should().Be("bookings_cancelled 1, event_signups 1, new_bookings 2");

        await app.ChangeAsync(db => db.Organizations.Single(o => o.Id == club).ClubModuleOff = true);
        Counts(await NewsAsync(owner)).Should().BeEmpty();
    }

    [Fact]
    public async Task WhoRenewedAndWhoWillNotAreTwoNumbers_SoThatNoLossIsToldAsASuccess()
    {
        await using var team = await ClubTeam.OpenAsync();
        var (anna, beat) = (await MemberAsync(team.Owner, "Anna", Now.AddDays(10)), await MemberAsync(team.Owner, "Beat", Now.AddDays(12)));
        foreach (var (member, stage) in new[] { (anna, "lapsed"), (beat, "renewed") })
            await AnswerAsync(await team.Owner.PostAsync("/api/renewals/stage", Body(new { memberId = member, endsAtUtc = await EndAsync(team.Owner, member), stage })));

        var news = await NewsAsync(team.Rep);

        Told(news).Should().HaveCount(2);
        Told(news)[1].Should().Match("member_not_renewing Anna Keller: will not renew (*").And.Subject.Should().NotContain("renewed");
        Told(news)[0].Should().Match("membership_renewed Beat Keller: renewed until * (*");
        Counts(news).Should().Be("members_not_renewing 1, memberships_renewed 1");
        // The person's own are counted in the same two numbers. Whoever leaves the club is named to them too.
        var own = await NewsAsync(team.Owner);
        Counts(own, "mine").Should().Be("members_not_renewing 1, memberships_renewed 1");
        Told(own).Should().ContainSingle().Which.Should().StartWith("member_not_renewing Anna Keller: will not renew (Olga Owner");
    }

    [Fact]
    public async Task WhatIDidThroughClaudeIsMineToo()
    {
        await using var team = await ClubTeam.OpenAsync();
        var (room, anna) = (await SpaceAsync(team.Owner, "Boardroom", 10), await MemberAsync(team.Owner, "Anna"));
        var claude = await team.App.ClaudeAsync(team.Owner, team.Org, "change");
        var booking = await AnswerAsync(await BookAsync(claude, room, Day(1, 10), Day(1, 11), 2, anna));
        await AnswerAsync(await claude.PutAsync($"/api/reservations/{booking.GetProperty("id")}", Body(new { status = "Cancelled", version = booking.GetProperty("version") })));

        var news = await NewsAsync(claude);

        Told(news).Should().BeEmpty();
        Counts(news, "mine").Should().Be("bookings_cancelled 1, new_bookings 1");
        Told(await NewsAsync(team.Rep)).Should().ContainSingle().Which.Should().StartWith("booking_cancelled Anna Keller").And.EndWith("(Olga Owner (Claude))");
    }

    private static async Task<string?> EndAsync(HttpClient person, Guid member) =>
        Items(await AnswerAsync(await person.PostAsync("/api/assistant/look/club", Body(new { what = "renewals" }))))
            .Single(r => r.GetProperty("memberId").GetGuid() == member).GetProperty("endsAtUtc").GetString();

    [Fact]
    public async Task ManyBookingsDoNotHideTheOneDealThatWasWon()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var rep = await ColleagueAsync(app, owner, club, "sales_rep");
        var steps = await PipelineAsync(owner);
        var deal = await IdAsync(rep.PostAsync("/api/deals", Body(new { name = "Villa", amount = 100, pipelineId = steps.Pipeline, dealStageId = steps.First })));
        await AnswerAsync(await rep.PutAsync($"/api/deals/{deal}", Body(new { dealStageId = steps.Won })));
        await app.ChangeAsync(db =>
        {
            for (var i = 0; i < 30; i++)
                db.ClubReservations.Add(new ClubReservation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, ResourceName = "Terrace", MemberName = $"Guest {i}", StartAtUtc = Day(1, 10), EndAtUtc = Day(1, 11), Status = "Confirmed",
                    CreatedAtUtc = Now.AddSeconds(-i), CreatedByName = "The desk", UpdatedAtUtc = Now,
                });
        });

        var news = await NewsAsync(owner, take: 24);

        Told(news)[0].Should().Be("deal_won Villa: CHF 100 (sales_rep)");
        Items(news).Skip(1).Select(i => i.GetProperty("title").GetString()).Should().Equal(Enumerable.Range(0, 6).Select(i => $"Guest {i}"), "a quarter of the places, the newest first");
        news.GetProperty("counts").GetProperty("new_bookings").GetInt32().Should().Be(30);
        Items(await NewsAsync(owner, take: 1)).Should().ContainSingle();
    }

    [Fact]
    public async Task WhatAColleagueWroteForMeComesFirst_WithTheirWords()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        var rep = await ColleagueAsync(app, owner, club, "sales_rep");
        var me = (await AnswerAsync(await rep.GetAsync("/api/auth/me"))).GetProperty("id").GetGuid();
        await app.ChangeAsync(db => db.Users.Single(u => u.Id == me).Name = "René Rep");
        Task<Guid> TaskAsync(string title, Guid? to = null, Guid? deal = null) => IdAsync(owner.PostAsync("/api/tasks", Body(new { title, assigneeId = to, dealId = deal })));
        async Task CommentAsync(HttpClient person, Guid task, string body) => await AnswerAsync(await person.PostAsync($"/api/tasks/{task}/comments", Body(new { body })));
        var (mine, theirs, hidden) = (await TaskAsync("Call Nora", me), await TaskAsync("Order wine"), await IdAsync(owner.PostAsync("/api/deals", Body(new { name = "Secret", amount = 1 }))));
        await AnswerAsync(await owner.PutAsync($"/api/deals/{hidden}", Body(new { isPrivate = true })));
        var lead = await IdAsync(owner.PostAsync("/api/leads", Body(new { name = "Nora Weiss", email = "nora@example.com", status = "New" })));

        await CommentAsync(owner, mine, "She rang back. " + new string('a', 400));
        await CommentAsync(rep, mine, "Good, I call her");
        await CommentAsync(owner, theirs, "Nobody is meant");
        await CommentAsync(owner, theirs, "@René Rep can you order it?");
        await CommentAsync(owner, await TaskAsync("Private", deal: hidden), "@René Rep not for you");
        foreach (var body in new[] { "@René what do you think?", "René was there" })
            await AnswerAsync(await owner.PostAsync("/api/activities", Body(new { type = "note", body, leadId = lead })));

        var news = await NewsAsync(rep);

        var written = Written(news);
        written.Should().HaveCount(3);
        written[0].Should().Be("Nora Weiss: @René what do you think? (owner)");
        written[1].Should().Be("Order wine: @René Rep can you order it? (owner)");
        written[2].Should().StartWith("Call Nora: She rang back. aaa").And.HaveLength("Call Nora: ".Length + 300 + " (owner)".Length);
        Told(news)[3].Should().Be("task_given Call Nora (owner)", "the task and what is said of it are two things");
        Counts(news).Should().StartWith("mentions 1").And.Contain("task_comments 3");
        Counts(news, "mine").Should().Be("task_comments 1");
        Written(await NewsAsync(owner)).Should().Equal("Call Nora: Good, I call her (René Rep)");
    }

    [Fact]
    public async Task APeriodHasOnlyWhatHappenedInIt()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            foreach (var days in new[] { -4, -3, -2, -1 })
                db.Leads.Add(new Lead { Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = $"Lead {-days}", Status = "New", CreatedAtUtc = Day(days, 12) });
            db.Leads.Add(new Lead { Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = "Lead at its end", Status = "New", CreatedAtUtc = Day(-1) });
            // Moved twice in the period, and won since.
            var deal = new Deal { Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = "Villa", IsWon = true, CreatedAtUtc = Day(-20), ClosedAtUtc = Day(-1, 9) };
            db.Deals.Add(deal);
            foreach (var (from, to, days, hour) in new[] { ("Enquiry", "Visit", -3, 8), ("Visit", "Offer sent", -3, 9), ("Offer sent", "Won", -1, 9) })
                db.DealStageChanges.Add(new DealStageChange { Id = Guid.NewGuid(), DealId = deal.Id, FromStageName = from, ToStageName = to, ChangedByUserId = Guid.NewGuid(), ChangedAtUtc = Day(days, hour) });
            db.ClubMembers.Add(new ClubMember { Id = Guid.NewGuid(), OrganizationId = club, OwnerUserId = ownerId, FirstName = "Nora", LastName = "Meier", Tier = "Gold", Status = "Active", JoinedAtUtc = Day(-2, 12) });
        });

        var news = await NewsAsync(owner, Named(-3), until: Named(-1));

        Told(news).Should().Equal("deal_moved Villa: from Visit to Offer sent", "new_member Nora Meier: Gold", "new_lead Lead 2", "new_lead Lead 3");
        Counts(news).Should().Be("deals_moved 1, new_leads 2, new_members 1");
        news.GetProperty("until").GetDateTime().Should().Be(Day(-1));
        (await NewsAsync(owner)).GetProperty("until").ValueKind.Should().Be(JsonValueKind.Null);
        await (await owner.PostAsync("/api/assistant/look/news", Body(new { since = Named(-1), until = Named(-1) }))).ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
    }

    [Fact]
    public async Task OfTheRestAFewAreTold_OfEachSort()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, club) = await ClubAsync(app);
        await app.ChangeAsync(db =>
        {
            var ownerId = db.Organizations.Single(o => o.Id == club).OwnerUserId;
            for (var i = 0; i < 20; i++) db.Leads.Add(new Lead { Id = Guid.NewGuid(), OrganizationId = club, UserId = ownerId, Name = $"Lead {i:00}", Status = "New", CreatedAtUtc = Now.AddMinutes(-i) });
            for (var i = 0; i < 3; i++)
                db.ClubReservations.Add(new ClubReservation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, ResourceName = "Terrace", MemberName = $"Guest {i}", StartAtUtc = Day(1, 10), EndAtUtc = Day(1, 11), Status = "Confirmed", CreatedAtUtc = Now.AddHours(-1).AddMinutes(-i), UpdatedAtUtc = Now,
                });
        });

        Items(await NewsAsync(owner, Named(-1))).Select(i => i.GetProperty("title").GetString())
            .Should().Equal("Lead 00", "Lead 01", "Lead 02", "Lead 03", "Lead 04", "Guest 0", "Guest 1", "Guest 2");
    }

    [Theory]
    [InlineData("""{ }""", "Say \"since\" when")]
    [InlineData("""{ "since": "friday" }""", "\"since\" is a day")]
    [InlineData("""{ "since": "2026-12-01T10:00:00" }""", "with its zone")]
    [InlineData("""{ "since": "2020-01-01" }""", "at most 31 days")]
    [InlineData("""{ "since": "2190-01-01" }""", "still to come")]
    public async Task WhenHasToBeSaid_AndNotTooFarBack(string question, string says)
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, _) = await ClubAsync(app);

        var refused = await owner.PostAsync("/api/assistant/look/news", new StringContent(question, System.Text.Encoding.UTF8, "application/json"));

        await refused.ShouldBeRefusedAsync(HttpStatusCode.BadRequest, "invalid");
        await refused.ShouldSayAsync(HttpStatusCode.BadRequest, says);
        await NewsAsync(owner, Named(-31));
    }
}
