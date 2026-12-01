namespace ACI.Application.DTOs;

/// <summary>
/// One line of the audit trail. Property names match the frontend's AuditEvent
/// (src/app/api/audit.ts) exactly so no client-side mapping is needed.
/// </summary>
public record AuditEventDto(
    Guid Id,
    string EntityType,
    Guid? EntityId,
    string? EntityLabel,
    string Action,
    string Summary,
    string ActorName,
    DateTime CreatedAtUtc,
    IReadOnlyList<AuditChangeDto>? Changes = null);

/// <summary>
/// One field a line's edit changed, with its value before and after (null when empty). The
/// field is a stable key the client names in each language: "phone", "owner", "status",
/// "pipeline.contractStatus"…
/// </summary>
public record AuditChangeDto(string Field, string? From, string? To);

/// <summary>
/// A line the client records itself (the frontend's logAudit). Who and when are
/// always the server's: a client-supplied actor name is ignored.
/// </summary>
public record RecordAuditEventRequest(
    string EntityType,
    Guid? EntityId,
    string? EntityLabel,
    string Action,
    string Summary);
