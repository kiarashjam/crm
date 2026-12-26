using System.Text.Json;
using System.Text.Json.Serialization;
using ACI.Application.Common;
using ACI.Application.DTOs;

namespace ACI.Application.Services;

/// <summary>
/// Where a session of Claude's may do less with tasks, leads, deals and contacts than the person it works for.
/// Null when it may ask this. What it may not is refused, never quietly left out.
/// </summary>
public static class AssistantWorkChanges
{
    private static readonly JsonSerializerOptions Camel = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>What Claude records of a lead's tracker: the first contact, the meeting, and why somebody dropped out.</summary>
    private sealed record Tracker(
        string? OutreachStatus, DateOnly? OutreachDate, string? ContactOutcome, DateOnly? MeetingDate, bool? MeetingAttended, bool? StillInterested,
        string? DropoutReason, string? DropoutReasonOther, int? DropoutReasonPhase)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Rest { get; init; }
    }

    // Claude is never shown them, so it would write over what it has not seen.
    public static Error? NotForClaude(this UpdateTaskRequest task) =>
        task is { Description: null, Notes: null } ? null : InTheApp("The description and the notes of a task are changed in the app. From Claude, write a comment.");

    public static Error? NotForClaude(this CreateLeadRequest lead) => NotForClaude(lead.PipelineState);

    public static Error? NotForClaude(this UpdateLeadRequest lead) => NotForClaude(lead.PipelineState);

    public static Error? NotForClaude(this UpdateDealRequest deal) =>
        deal is { IsPrivate: null, TeamId: null } ? null : InTheApp("Who may see a deal is changed in the app.");

    public static Error? NotForClaude(this UpdateContactRequest contact) =>
        contact.DoNotContact == false ? InTheApp("That somebody may be written to again is recorded in the app.") : null;

    /// <summary>
    /// The app would keep a word that its tracker does not have, and read it as nothing. Its page asks why
    /// somebody dropped out; so does this.
    /// </summary>
    private static Error? NotForClaude(string? changes)
    {
        if (changes == null) return null;
        Tracker? tracker;
        try
        {
            tracker = JsonSerializer.Deserialize<Tracker>(changes, Camel);
        }
        catch (JsonException)
        {
            tracker = null;
        }
        if (tracker == null)
            return DomainErrors.AssistantDoor.Unanswerable("\"pipelineState\" is a JSON object of the steps to change: words from the lists, a day as 2027-03-14, true or false.");
        if (tracker.Rest is { Count: > 0 } rest)
            return InTheApp($"The contract, the signature and the deposit are recorded in the app, and so is \"{rest.Keys.First()}\".");

        var unknown = Unknown("outreachStatus", tracker.OutreachStatus, Choices("outreachStatus"))
            ?? Unknown("contactOutcome", tracker.ContactOutcome, Choices("contactOutcome"))
            ?? Unknown("dropoutReason", tracker.DropoutReason, Words(LeadTracker.DropoutReasons));
        if (unknown != null) return unknown;
        if ((tracker.ContactOutcome == "not_interested" || tracker.StillInterested == false) && tracker.DropoutReason == null)
            return DomainErrors.AssistantDoor.Unanswerable($"Say why they dropped out, in \"dropoutReason\": {string.Join(", ", Words(LeadTracker.DropoutReasons))}.");
        return tracker.DropoutReason == "other" && string.IsNullOrWhiteSpace(tracker.DropoutReasonOther)
            ? DomainErrors.AssistantDoor.Unanswerable("Say in \"dropoutReasonOther\" what the other reason is.")
            : null;

        static List<string> Words(IReadOnlyList<NamedChoice> choices) => choices.Select(c => c.Id).ToList();
        static List<string> Choices(string field) => Words(LeadTracker.Steps.SelectMany(s => s.Questions).Single(q => q.Field == field).Choices);
        static Error? Unknown(string field, string? word, List<string> known) =>
            word == null || known.Contains(word) ? null : DomainErrors.AssistantDoor.UnknownChoice(field, word, known);
    }

    private static Error InTheApp(string why) => new(DomainErrors.AssistantDoor.NotForAssistant.Code, why);
}
