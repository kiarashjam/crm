using System.Text.Json.Serialization;
using ACI.Application.Common;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <summary>
/// Moves an application one step, for Claude: into review, onto the waiting list, to a no, or back to the start. The
/// applicant is told of none of them. A yes makes the member and starts the dues, so it stays in the app.
/// </summary>
/// <remarks>
/// The app's own address (<see cref="IClubApplications.SetStatusAsync"/>) writes over the committee's notes and answers
/// with them. Claude is not shown them, so what the person says with a step is added below what stands there.
/// </remarks>
public interface IAssistantApplications
{
    /// <param name="userName">Stands with the note, for whoever reads it later. In a session of Claude it says so.</param>
    Task<Result<AssistantApplicationAnswer>> MoveAsync(Guid userId, string? userName, Guid organizationId, Guid applicationId, AssistantApplicationStep step, CancellationToken ct = default);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantApplicationStep
{
    public const int MaxNote = 500;

    /// <summary>Submitted (which opens it again), under review, waitlisted or rejected. Left out, it stays where it is and only the note is added.</summary>
    public string? State { get; init; }

    /// <summary>Why, or what the committee should know: at most <see cref="MaxNote"/> characters.</summary>
    public string? Note { get; init; }

    /// <summary>The version the step was decided on.</summary>
    public Guid? Version { get; init; }
}

/// <param name="Was">Where it stood before.</param>
public sealed record AssistantApplicationAnswer(Guid Id, string Name, string State, string Was, Guid Version);

/// <inheritdoc cref="IAssistantApplications"/>
public sealed class AssistantApplications : IAssistantApplications
{
    /// <summary>What the committee's notes hold in the app too.</summary>
    private const int MostNotes = 2000;

    private static readonly IReadOnlyList<string> Steps = ApplicationStatuses.All.Where(s => s != ApplicationStatuses.Approved).ToList();

    private readonly IClubApplications _applications;
    private readonly IAssistantWorkspace _workspace;

    public AssistantApplications(IClubApplications applications, IAssistantWorkspace workspace)
    {
        _applications = applications;
        _workspace = workspace;
    }

    public async Task<Result<AssistantApplicationAnswer>> MoveAsync(Guid userId, string? userName, Guid organizationId, Guid applicationId, AssistantApplicationStep step, CancellationToken ct = default)
    {
        if (step.State != null && LookInput.Same(step.State, ApplicationStatuses.Approved))
            return new Error(DomainErrors.AssistantDoor.NotForAssistant.Code, "Approving an application makes the member and starts the dues, so it is done in the app.");
        var to = step.State == null ? null : Steps.FirstOrDefault(s => LookInput.Same(s, step.State));
        if (step.State != null && to == null) return DomainErrors.AssistantDoor.UnknownChoice("step of an application", step.State, Steps.Select(LookInput.Plain).ToList());
        var note = step.Note?.Trim() ?? "";
        if (to == null && note.Length == 0) return DomainErrors.AssistantDoor.Unanswerable("Say where the application goes (\"state\"), or what the committee should know (\"note\").");
        if (note.Length > AssistantApplicationStep.MaxNote) return DomainErrors.AssistantDoor.Unanswerable($"\"note\" can be at most {AssistantApplicationStep.MaxNote} characters.");

        var read = await _applications.GetAsync(organizationId, applicationId, ct);
        if (read.IsFailure) return DomainErrors.AssistantDoor.NoSuchRecord;
        var was = read.Value;
        if (step.Version is Guid version && version != was.Version) return DomainErrors.Application.Changed;
        if (was.Status == ApplicationStatuses.Approved) return DomainErrors.Application.ApprovedLocked;
        // A notes field that is sent replaces the notes, so what stands there goes along, and the version keeps it from being an older one.
        string? notes = null;
        if (note.Length > 0)
        {
            var day = RegionalSettings.TodayIn(await _workspace.ZoneAsync(organizationId, ct), DateTime.UtcNow);
            var line = $"{day:dd.MM.yyyy}, {userName}: {note}";
            notes = string.IsNullOrWhiteSpace(was.ReviewerNotes) ? line : $"{was.ReviewerNotes}\n{line}";
            if (notes.Length > MostNotes) return DomainErrors.AssistantDoor.Unanswerable("The committee's notes on this application are full, so nothing was written. Shorten them in the app first.");
        }
        var moved = await _applications.SetStatusAsync(organizationId, applicationId, userId, new ApplicationStatusRequest { Status = to ?? was.Status, ReviewerNotes = notes, Version = was.Version }, ct);
        if (moved.IsFailure) return moved.Error;
        return new AssistantApplicationAnswer(applicationId, $"{was.FirstName} {was.LastName}".Trim(), LookInput.Plain(moved.Value.Status), LookInput.Plain(was.Status), moved.Value.Version);
    }
}
