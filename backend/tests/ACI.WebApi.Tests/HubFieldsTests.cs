using System.Text.Json;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.Extensions.DependencyInjection;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// What people see in Claude. Its side sends exactly these filters and reads exactly these fields. If one is renamed
/// or removed here, answers in Claude fail, or lose something without anybody noticing. So tell its side first (it
/// ships from another repository), and then change this list.
/// </summary>
public class HubFieldsTests
{
    private const string Lead = "id name email phone companyName jobTitle city contactPersonName kind source status leadScore description createdAtUtc lastContactedAt "
        + "assignedToUserId assignedToName firstResponseAtUtc firstResponseDueAtUtc slaBreached convertedToContactId convertedToDealId isConverted";
    private const string Deal = "id name amount currency stage dealStageName pipelineId pipelineName assigneeName companyName contactName expectedCloseDateUtc probability "
        + "description isWon closedAtUtc closedReason isPrivate isStale idleSinceUtc";
    private const string Contact = "id name email phone jobTitle companyName description doNotContact preferredContactMethod convertedFromLeadId";
    private const string Activity = "type subject body occurredAtUtc createdByName outcome durationMinutes direction";

    [Fact]
    public async Task Every_filter_and_field_that_Claudes_side_uses_is_still_there()
    {
        await using var app = new CustomWebApplicationFactory();
        var (owner, me) = await SignInAsync(app, "owner@example.com");
        var club = await CreateAsync(app, me, "Lake Club");
        owner.In(club);
        var (now, noon, member) = (DateTime.UtcNow, WorkspaceToday.AddHours(12), Guid.NewGuid());
        var missing = new List<string>();

        // What is sent has to come back: a field with another name here would be dropped without a word.
        async Task<string> Sends(string path, object body)
        {
            using var answer = await ClaudeDoor.JsonAsync(await owner.PostAsync(path, Body(body)));
            foreach (var sent in JsonSerializer.SerializeToElement(body, Json).EnumerateObject())
                if (!answer.RootElement.TryGetProperty(sent.Name, out var kept) || kept.ValueKind == JsonValueKind.Null) missing.Add($"{path}: {sent.Name}, which was sent");
            return answer.RootElement.GetProperty("id").GetString()!;
        }

        var lead = await Sends("/api/leads", new { name = "Nora Keller", email = "nora@example.com", status = "New" });
        var contact = await Sends("/api/contacts", new { name = "Nora Keller", email = "nora.keller@example.com" });
        var deal = await Sends("/api/deals", new { name = "Nora's membership", amount = 25000, currency = "CHF", expectedCloseDateUtc = WorkspaceToday.AddDays(1) });
        await Sends("/api/activities", new { type = "call", body = "Wants to visit.", occurredAtUtc = now.AddDays(-1), durationMinutes = 15, leadId = lead });
        await Sends("/api/activities", new { type = "meeting", body = "Came to visit.", dealId = deal });
        await Sends("/api/activities", new { type = "note", body = "Likes the lake.", contactId = contact });
        await Sends("/api/tasks", new { title = "Call Nora", description = "About the visit", dueDateUtc = now.AddDays(-2), assigneeId = me, leadId = lead });
        await Sends("/api/tasks", new { title = "Send the offer", dueDateUtc = now.AddDays(1), dealId = deal });
        await Sends("/api/tasks", new { title = "Send a card", dueDateUtc = now.AddDays(1), contactId = contact });
        await app.ChangeAsync(db =>
        {
            Deal Of(string name, DateTime? closes, bool? won = null) => new()
            {
                Id = Guid.NewGuid(), UserId = me, OrganizationId = club, AssigneeId = me, Name = name, Value = "4000", Currency = "CHF", CreatedAtUtc = now.AddHours(-1),
                ExpectedCloseDateUtc = closes, IsWon = won, ClosedAtUtc = won == null ? null : now.AddMinutes(-1),
            };
            db.Deals.AddRange(Of("Late", now.AddDays(-40)), Of("Without a day", null), Of("Won", null, true), Of("Lost", null, false));
            db.Companies.Add(new Company { Id = Guid.NewGuid(), UserId = me, OrganizationId = club, Name = "Nora Hotels", CreatedAtUtc = now });
            db.ClubMembers.Add(new ClubMember
            {
                Id = member, OrganizationId = club, OwnerUserId = me, FirstName = "Nora", LastName = "Meier", Email = "nora.meier@example.com", Tier = "Gold", Status = "Active",
                JoinedAtUtc = noon.AddDays(3).AddYears(-5), RenewsAtUtc = now.AddDays(10),
            });
            foreach (var start in new[] { noon, now.AddDays(3) })
                db.ClubReservations.Add(new ClubReservation
                {
                    Id = Guid.NewGuid(), OrganizationId = club, MemberId = member, MemberName = "Nora Meier", ResourceId = Guid.NewGuid(), ResourceName = "Salon", PartySize = 4,
                    StartAtUtc = start, EndAtUtc = start.AddHours(1), Status = ReservationStatuses.Confirmed, CreatedAtUtc = now, UpdatedAtUtc = now,
                });
            db.ClubEvents.Add(new ClubEvent
            {
                Id = Guid.NewGuid(), OrganizationId = club, Name = "Gala", Status = ClubEventStatuses.Published, Capacity = 40, StartAtUtc = now.AddDays(3), EndAtUtc = now.AddDays(4), CreatedAtUtc = now, UpdatedAtUtc = now,
            });
            db.ClubApplications.Add(new ClubApplication
            {
                Id = Guid.NewGuid(), OrganizationId = club, FirstName = "Theo", LastName = "Kim", Email = "theo@example.com", RequestedTier = "Gold", Status = ApplicationStatuses.Submitted, SubmittedAtUtc = now,
            });
        });

        var addresses = app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>().ApiDescriptionGroups.Items.SelectMany(group => group.Items).ToList();
        async Task Reads(string path, string within, string fields)
        {
            var (address, query) = path.Split('?') is [var before, var after] ? (before, after) : (path, "");
            var filters = addresses.Where(a => a.HttpMethod == "GET" && $"/{a.RelativePath}".Equals(address, StringComparison.OrdinalIgnoreCase)).SelectMany(a => a.ParameterDescriptions).Select(p => p.Name);
            missing.AddRange(query.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(part => part.Split('=')[0]).Except(filters, StringComparer.OrdinalIgnoreCase).Select(name => $"{address}: the filter {name}"));
            using var answer = await ClaudeDoor.JsonAsync(await owner.GetAsync(path));
            missing.AddRange(fields.Split(' ').Select(field => within + field).Where(field => !Has(answer.RootElement, field)).Select(field => $"{address}: {field}"));
        }

        var period = $"from={now.AddDays(-5):yyyy-MM-ddTHH:mm:ssZ}&to={now.AddDays(5):yyyy-MM-ddTHH:mm:ssZ}";
        await Reads("/api/leads?search=Nora&converted=active&sortBy=createdAt&sortDir=desc&page=1&pageSize=100", "items.", Lead);
        await Reads("/api/leads", "", "totalCount");
        await Reads($"/api/leads/{lead}", "", Lead);
        await Reads("/api/deals/board?take=100", "", "pipelineName columns.dealStageId columns.name columns.isWon columns.isLost columns.hasMore");
        await Reads($"/api/deals/board?search=Nora&mine=true&closeTo={now.AddDays(9):yyyy-MM-dd}&take=100", "columns.deals.", Deal);
        await Reads($"/api/deals/board?unassigned=true&staleOnly=true&pipelineId=", "", "columns");
        await Reads($"/api/deals/{deal}", "", Deal);
        await Reads($"/api/contacts/{contact}", "", Contact);
        await Reads($"/api/activities/lead/{lead}", "", Activity);
        await Reads($"/api/activities/deal/{deal}", "", Activity);
        await Reads($"/api/activities/contact/{contact}", "", Activity);
        await Reads("/api/search?q=Nora", "leads.", Lead);
        await Reads("/api/search?q=Nora", "deals.", Deal);
        await Reads("/api/search?q=Nora", "contacts.", Contact);
        await Reads("/api/search?q=Nora", "companies.", "id name industry");
        await Reads($"/api/calendar?{period}&scope=team", "", "truncated entries.kind entries.title entries.startUtc entries.day entries.link entries.status entries.detail entries.who");
        await Reads("/api/tasks?overdueOnly=true&scope=mine&pageSize=20", "", "totalCount items.id items.title items.dueDateUtc items.assigneeName items.leadName items.dealName items.contactName");
        await Reads("/api/agent/brief", "now.", "timeZone sections.key sections.title sections.count sections.lines.text sections.lines.link");
        await Reads("/api/club-reports/today", "", "date checkIns reservations.count eventsThisWeek.count applications.count anniversaries.firstName anniversaries.lastName anniversaries.date anniversaries.years");
        await Reads("/api/club-reports/today", "reservations.items.", "memberName resourceName partySize startAtUtc status");
        await Reads("/api/club-reports/today", "eventsThisWeek.items.", "id name startAtUtc capacity registeredCount");
        await Reads("/api/club-reports/today", "applications.items.", "firstName lastName requestedTier occupation status");
        await Reads("/api/members/lookup?name=Nora&renewsWithinDays=30", "", "total items.id items.name items.tier items.status items.joinedAtUtc items.renewsAtUtc");
        await Reads("/api/members/lookup?name=Nora", "items.nextBooking.", "startAtUtc resourceName partySize");
        await Reads($"/api/reporting/summary?{period}&scope=org", "", "winRate averageSalesCycleDays weighted.currency weighted.value weighted.missing activities.total activities.byType.key activities.byType.count");
        foreach (var deals in new[] { "open.", "created.", "won.", "lost." })
            await Reads("/api/reporting/summary", deals, "count byCurrency.currency byCurrency.value byCurrency.unreadable");
        await Reads("/api/reporting/summary", "byOwner.", "ownerName currency openCount openValue wonCount wonValue lostCount");
        await Reads("/api/reporting/summary", "leads.", "active created converted bySource.key bySource.count");
        await Reads("/api/reporting/forecast?months=3&scope=org", "", "overdue.count noCloseDate.count");
        await Reads("/api/reporting/forecast", "rows.", "month currency count value weighted missing wonCount wonValue");
        // Last, as the first pipeline changes the board.
        await Sends("/api/pipelines", new { name = "Memberships" });
        await Reads("/api/pipelines", "", "id");

        missing.Should().BeEmpty();
    }

    /// <summary>Whether the answer has this field, such as "items.name". In a list, one entry with it is enough.</summary>
    private static bool Has(JsonElement element, string field)
    {
        if (element.ValueKind == JsonValueKind.Array) return element.EnumerateArray().Any(entry => Has(entry, field));
        var parts = field.Split('.', 2);
        return element.ValueKind == JsonValueKind.Object && element.TryGetProperty(parts[0], out var value) && (parts.Length == 1 || Has(value, parts[1]));
    }
}
