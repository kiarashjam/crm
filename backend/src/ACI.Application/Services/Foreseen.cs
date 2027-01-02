namespace ACI.Application.Services;

/// <summary>What a change would lead to, worked out by the code that makes the change, with nothing saved.</summary>
/// <param name="Record">The record as it would be: a copy, never to be saved.</param>
/// <param name="Before">The status, or the stage, it has now, or the venue of a visit; null for something new.</param>
/// <param name="After">The one it would have.</param>
public sealed record Foreseen(object Record, string? Before, string? After)
{
    /// <summary>What the workspace's rules would be told.</summary>
    public IReadOnlyList<(string Trigger, AutomationEvent Event)> Events { get; init; } = [];

    /// <summary>When they would be, if not at once: a task becomes overdue on its day.</summary>
    public DateTime? AtUtc { get; init; }

    /// <summary>Whose bell would ring, unless they make the change themselves.</summary>
    public Guid? Tells { get; init; }

    /// <summary>Whether a program connected by webhook would hear of it, when there is one.</summary>
    public bool Posted { get; init; }

    public IReadOnlyList<AlsoForeseen> Also { get; init; } = [];
}

/// <summary>What else would follow.</summary>
/// <param name="What">
/// charge, collect, waiting_list, webhook, website_confirms, website_declines, reminder_stays, answered_already, points (Amount of
/// them), visit (the check-in that is taken back, made At), for_good (this person cannot take it back) or out_of_sight (whoever
/// makes the change does not see the private deal afterwards).
/// </param>
/// <param name="Who">Who pays, waits, is written to, gets the points or was here.</param>
public sealed record AlsoForeseen(string What, string? Who = null, decimal? Amount = null, string? Currency = null, DateTime? At = null);
