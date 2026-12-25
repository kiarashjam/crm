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
        // Made for Claude (AssistantFindController): they only read, the POST ones too.
        "GET /api/assistant/look/record/{kind}/{id:guid}",
        "GET /api/assistant/look/people",
        "GET /api/assistant/look/choices",
        "POST /api/assistant/look/search",
        "POST /api/assistant/look/activity",
        "POST /api/assistant/look/changes",
    };

    public static readonly IReadOnlySet<string> Changing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "POST /api/activities",
        "POST /api/tasks",
    };

    /// <summary>The address a request found, as the lists name it; null when it found none.</summary>
    public static string? Of(HttpContext context) =>
        context.GetEndpoint() is RouteEndpoint route ? $"{context.Request.Method} /{route.RoutePattern.RawText?.TrimStart('/')}" : null;

    public static bool Allow(string? address, bool changes) =>
        address != null && (Reading.Contains(address) || (changes && Changing.Contains(address)));
}
