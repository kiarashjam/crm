using ACI.Application.DTOs;
using ACI.Application.Interfaces;

namespace ACI.WebApi.Extensions;

/// <summary>
/// A change that Claude makes stands under the person's own name: it is theirs. Where the app writes no history of
/// such a change by itself, a line in the record's says that it came through Claude, by "Anna Muster (Claude)".
/// </summary>
public static class ClaudeHistory
{
    public static Task ClaudeChangedAsync(this IAuditService audit, ICurrentUserService person, string type, Guid id, string? name, string line) =>
        // The change is saved by now, so the line is written also when the caller has gone.
        audit.RecordAsync(person.UserId!.Value, person.UserName, person.CurrentOrganizationId, new RecordAuditEventRequest(type, id, name, "updated", line), CancellationToken.None);
}
