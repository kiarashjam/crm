namespace ACI.Domain.Entities;

/// <summary>
/// One line of the audit trail: who did what to which record, and when.
/// </summary>
/// <remarks>
/// Append-only. Most rows are written by the server as part of the same save
/// that changed the record (see <c>AuditTrail</c> in Infrastructure), so they
/// cannot drift from what actually happened. The actor and time are always set
/// by the server, never taken from a client.
/// </remarks>
public class AuditEvent : Common.BaseEntity
{
    /// <summary>The workspace the record belongs to; null for a personal workspace.</summary>
    public Guid? OrganizationId { get; set; }

    /// <summary>The record's owner. Scopes a personal workspace's history to that user.</summary>
    public Guid OwnerUserId { get; set; }

    /// <summary>One of <see cref="AuditVocabulary.EntityTypes"/>.</summary>
    public string EntityType { get; set; } = string.Empty;

    public Guid? EntityId { get; set; }

    /// <summary>The record's name at the time, so the line still reads after a delete.</summary>
    public string? EntityLabel { get; set; }

    /// <summary>One of <see cref="AuditVocabulary.Actions"/>.</summary>
    public string Action { get; set; } = string.Empty;

    public string Summary { get; set; } = string.Empty;

    /// <summary>
    /// The fields an edit changed, each with its value before and after, as JSON written by
    /// <see cref="AuditChanges"/>. Null for a line that changed no field, and for a record whose
    /// edits keep no values. A record's page shows them; the summary still reads without them.
    /// </summary>
    /// <remarks>
    /// The values are about a person (an old phone, a past address), so they are taken off when
    /// that person is erased and when the retention settings remove the names on older lines.
    /// </remarks>
    public string? Changes { get; set; }

    /// <summary>
    /// Whether the deal, or the one the task was on, was private when the line was written. The
    /// line that says it was deleted decides by this who goes on reading its history. Null for
    /// every other record, for a line a client sent, and for one from before this was kept.
    /// </summary>
    public bool? IsPrivate { get; set; }

    /// <summary>Null when the change had no signed-in user behind it (a worker, a public form).</summary>
    public Guid? ActorUserId { get; set; }

    public string ActorName { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>
/// The words the audit trail uses. They match the client's <c>AuditEntity</c> and
/// <c>AuditAction</c> types (src/app/api/audit.ts), which render them.
/// </summary>
public static class AuditVocabulary
{
    public static readonly IReadOnlySet<string> EntityTypes = new HashSet<string>(StringComparer.Ordinal)
    {
        "lead", "contact", "company", "deal", "task", "sequence", "automation",
        // Club money: written by the server alone, from the save that changed it.
        "charge", "payment", "gift_card", "tab", "subscription", "donation", "member",
        // An application to the club that Claude moved for somebody (IAssistantApplications).
        "application",
        // A person's data exported or erased, and the retention runs: written by the server,
        // and naming nobody where the line is about an erasure.
        "privacy",
    };

    public static readonly IReadOnlySet<string> Actions = new HashSet<string>(StringComparer.Ordinal)
    {
        "created", "updated", "deleted", "status_changed", "assigned", "email_sent", "merged", "converted",
        // A lead's conversion undone: it is an open lead again.
        "unconverted",
        // A money record taken back: it stays, marked void, instead of being deleted.
        "voided",
        // Everything held about a person downloaded; a person erased; data past its
        // retention period removed.
        "exported", "erased", "purged",
    };

    /// <summary>The actor name for a change with no signed-in user behind it.</summary>
    public const string SystemActor = "System";
}

/// <summary>One field an edit changed: which one, and its value before and after, as a person reads them.</summary>
/// <param name="Field">
/// A stable key the client names in each language: the property in camelCase ("phone"), the
/// record a link points at ("company", "owner"), or "pipeline.&lt;step&gt;" for a pipeline step.
/// </param>
/// <param name="From">Null when the field was empty before.</param>
/// <param name="To">Null when the edit emptied it.</param>
public sealed record AuditChange(string Field, string? From, string? To);

/// <summary>Writes and reads <see cref="AuditEvent.Changes"/>.</summary>
public static class AuditChanges
{
    /// <summary>
    /// How long a value may be. A history line says what changed, not the whole of a long
    /// description or note: that stays on the record, where its own rules keep it.
    /// </summary>
    public const int MaxValueLength = 120;

    // Accented names stay as they are rather than as escape codes: the erasure finds a
    // person's name in the column by plain text, and a name hidden behind escapes would stay behind.
    private static readonly System.Text.Json.JsonSerializerOptions Options = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>The changes as JSON, each value clipped; null when there are none.</summary>
    public static string? Write(IEnumerable<AuditChange> changes)
    {
        var list = changes.Select(c => c with { From = Clip(c.From), To = Clip(c.To) }).ToList();
        return list.Count == 0 ? null : System.Text.Json.JsonSerializer.Serialize(list, Options);
    }

    /// <summary>The changes a line holds; none for a line without, or with something unreadable.</summary>
    public static IReadOnlyList<AuditChange> Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<AuditChange>();
        try
        {
            return System.Text.Json.JsonSerializer.Deserialize<List<AuditChange>>(json, Options)?
                .Where(c => !string.IsNullOrEmpty(c.Field)).ToList() ?? new List<AuditChange>();
        }
        catch (System.Text.Json.JsonException)
        {
            return Array.Empty<AuditChange>();
        }
    }

    /// <summary>The same changes with every value passed through <paramref name="value"/>: how an erasure replaces a name.</summary>
    public static string? Map(string? json, Func<string?, string?> value) =>
        Write(Read(json).Select(c => c with { From = value(c.From), To = value(c.To) }));

    private static string? Clip(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var flat = text.ReplaceLineEndings(" ").Trim();
        return flat.Length <= MaxValueLength ? flat : flat[..(MaxValueLength - 1)] + "…";
    }
}
