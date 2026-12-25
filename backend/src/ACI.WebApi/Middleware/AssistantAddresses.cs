using Microsoft.AspNetCore.Routing;

namespace ACI.WebApi.Middleware;

/// <summary>
/// The only addresses a session of Claude's may call (AssistantGate): one list for looking things
/// up, one more for changes. An address nobody put here is refused, so one added next year stays
/// closed to Claude until somebody decides otherwise.
/// </summary>
/// <remarks>
/// The lists are a security decision. Read an address's whole answer before adding it: whoever
/// steals such a session can read all of it. None may return passwords, keys, bank details,
/// salaries or health information, or act on a workspace named in its own route or body. The
/// lists hold exactly what Claude's side calls, and nothing for later.
/// </remarks>
public static class AssistantAddresses
{
    public static readonly IReadOnlySet<string> Reading = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "GET /api/search",
        "GET /api/leads",
        "GET /api/leads/{id:guid}",
        "GET /api/pipelines",
        "GET /api/deals/board",
        "GET /api/deals/{id:guid}",
        "GET /api/contacts/{id:guid}",
        "GET /api/activities/lead/{leadId:guid}",
        "GET /api/activities/deal/{dealId:guid}",
        "GET /api/activities/contact/{contactId:guid}",
        "GET /api/calendar",
        // These three come without who owes what (AssistantAnswers).
        "GET /api/tasks",
        "GET /api/agent/brief",
        "GET /api/club-reports/today",
        // Not GET /api/members, which holds every member's dues, balance and notes.
        "GET /api/members/lookup",
        "GET /api/reporting/summary",
        "GET /api/reporting/forecast",
        // Made for Claude: the club's day, without money, notes and how to reach anybody (IAssistantClub).
        "POST /api/assistant/look/club",
        // What changed since somebody last looked, the recap email's figures and why leads and deals
        // were lost, from what their own pages show them (IAssistantNews, IAssistantFigures).
        "POST /api/assistant/look/news",
        "POST /api/assistant/look/recap",
        "POST /api/assistant/look/reasons",
        // As their pages show them to everybody: price lists, prepared emails, and what is sent by itself.
        "GET /api/catalog",
        "GET /api/products",
        "GET /api/email-templates",
        "GET /api/automations",
        "GET /api/sequences",
        "GET /api/campaigns",
        // Made for Claude (AssistantFindController): they only read, the POST ones too.
        "GET /api/assistant/look/record/{kind}/{id:guid}",
        "GET /api/assistant/look/people",
        "GET /api/assistant/look/choices",
        "POST /api/assistant/look/search",
        "POST /api/assistant/look/activity",
        "POST /api/assistant/look/changes",
        // POST because of all they can be asked; they change nothing (AssistantSalesController, AssistantWorkController).
        "POST /api/assistant/look/deals",
        "POST /api/assistant/look/leads",
        "POST /api/assistant/look/work",
        "POST /api/assistant/look/effects",
        // One task and one company as they are, so that a change to them can be taken back.
        "GET /api/tasks/{id:guid}",
        "GET /api/companies/{id:guid}",
    };

    public static readonly IReadOnlySet<string> Changing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "POST /api/activities",
        "POST /api/tasks",
        // A booking, a place at an event and a renewal's mark: less than the person may (AssistantClubChanges).
        "POST /api/reservations",
        "PUT /api/reservations/{id:guid}",
        "POST /api/events/{eventId:guid}/attendees",
        "PUT /api/events/{eventId:guid}/attendees/{attendeeId:guid}",
        "POST /api/renewals/stage",
        // The sales work and its tasks: less than the person may (AssistantWorkChanges), and a task's answer without who owes what.
        "PUT /api/tasks/{id:guid}",
        "PATCH /api/tasks/{id:guid}/status",
        "PATCH /api/tasks/{id:guid}/assign",
        "POST /api/tasks/{id:guid}/comments",
        "PUT /api/activities/{id:guid}",
        "POST /api/leads",
        "PUT /api/leads/{id:guid}",
        "PUT /api/leads/{id:guid}/assign",
        "POST /api/leads/meetings/{id:guid}/approve",
        "POST /api/leads/meetings/{id:guid}/decline",
        "PATCH /api/sequences/enrollments/{id:guid}",
        "POST /api/deals",
        "PUT /api/deals/{id:guid}",
        "POST /api/contacts",
        "PUT /api/contacts/{id:guid}",
        "POST /api/companies",
        "PUT /api/companies/{id:guid}",
        "POST /api/assistant/tags",
    };

    /// <summary>The address a request found, as the lists name it; null when it found none.</summary>
    public static string? Of(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint route ? $"{context.Request.Method} /{route.RoutePattern.RawText?.TrimStart('/')}" : null;

    public static bool Allow(string? address, bool changes) =>
        address != null && (Reading.Contains(address) || (changes && Changing.Contains(address)));
}
