using System.Globalization;
using System.Text;
using System.Text.Json;
using ACI.Domain.Entities;

namespace ACI.Application.Common;

/// <summary>A value a workspace's records may hold: how it is stored, and what people call it.</summary>
public sealed record NamedChoice(string Id, string Name);

/// <summary>
/// A lead's tracker in words: its five steps, what may be recorded at each, and why a lead was
/// lost. The codes are those stored in PipelineState; the words are the English labels of
/// <c>src/app/pages/leads/leadPipeline.ts</c>, which LeadTrackerTests compares.
/// </summary>
public static class LeadTracker
{
    /// <param name="Field">The field of PipelineState that holds the answer.</param>
    /// <param name="DayField">The field that holds its day; null when the answer has none.</param>
    public sealed record Question(string Field, string? DayField, IReadOnlyList<NamedChoice> Choices);

    public sealed record Step(string Name, IReadOnlyList<Question> Questions);

    /// <summary>In the order of the phases (<see cref="LeadPhases"/>).</summary>
    public static readonly IReadOnlyList<Step> Steps =
    [
        new("Outreach",
        [
            new("outreachStatus", "outreachDate", [new("attempted_no_answer", "Attempted contact — no answer"), new("contacted", "Contacted")]),
            new("contactOutcome", "meetingDate",
                [new("meeting_scheduled", "Meeting scheduled"), new("follow_up", "To be scheduled / follow-up"), new("not_interested", "Not interested")]),
        ]),
        new("Meeting",
        [
            new("meetingAttended", null, [new("true", "They came"), new("false", "They did not come")]),
            new("stillInterested", null, [new("true", "Still interested"), new("false", "Not interested any more")]),
        ]),
        new("Contract",
        [
            new("contractStatus", "contractSentDate",
                [new("yes", "Sent"), new("to_be_sent", "To be sent"), new("profile_rejected", "Profile rejected"), new("no_longer_interested", "No longer interested")]),
        ]),
        new("Signature", [new("contractSigned", "signatureDate", [new("yes", "Signed"), new("pending", "Pending"), new("no", "Not signed")])]),
        new("Deposit", [new("depositStatus", "paymentDate", [new("paid", "Paid"), new("pending", "Not paid yet"), new("not_paid", "Never paid")])]),
    ];

    /// <summary>Why a customer walked away.</summary>
    public static readonly IReadOnlyList<NamedChoice> DropoutReasons =
    [
        new("no_response", "No Response"),
        new("relocating", "Relocating Outside Switzerland"),
        new("not_within_budget", "Membership Fee Considered Too High"),
        new("project_expectations", "Project Did Not Meet Expectations"),
        new("has_kids", "Children Not Permitted"),
        new("location_too_far", "Location Considered Too Far"),
        new("too_soon", "Unable to Commit or Plan This Far in Advance"),
        new("insufficient_time", "Insufficient Time to Justify Membership"),
        new("other", "Other Reason"),
    ];

    /// <summary>Why the workspace turned someone down.</summary>
    public static readonly IReadOnlyList<NamedChoice> RejectionReasons =
    [
        new("does_not_meet_criteria", "Does not meet membership criteria"),
        new("incomplete_application", "Application incomplete"),
        new("references_or_background", "References or background check"),
        new("no_capacity", "No capacity / waiting list"),
        new("conduct_or_conflict", "Conduct or conflict of interest"),
        new("other", "Other"),
    ];

    /// <summary>Its fields as the history on the page of a lead names them, in <c>src/app/i18n/locales/en/leadHistory.ts</c>.</summary>
    public static readonly IReadOnlyDictionary<string, string> FieldNames = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["outreachStatus"] = "Outreach",
        ["outreachDate"] = "Contact date",
        ["contactOutcome"] = "Outcome of the contact",
        ["meetingDate"] = "Meeting date",
        ["meetingAttended"] = "Came to the meeting",
        ["stillInterested"] = "Still interested",
        ["contractStatus"] = "Contract",
        ["contractSentDate"] = "Contract sent on",
        ["contractSigned"] = "Signature",
        ["signatureDate"] = "Signed on",
        ["depositStatus"] = "Deposit",
        ["depositPaid"] = "Deposit paid",
        ["paymentDate"] = "Paid on",
        ["dropoutReason"] = "Reason for dropping out",
        ["dropoutReasonOther"] = "Reason for dropping out (details)",
        ["dropoutReasonPhase"] = "Dropped out at step",
        ["rejectionReason"] = "Reason for declining",
        ["rejectionReasonOther"] = "Reason for declining (details)",
    };

    /// <summary>A step in the history ("pipeline.contractSigned": "pending") as people read it ("Signature": "Pending"). Any other change is as it was.</summary>
    public static AuditChange InWords(AuditChange change)
    {
        const string step = "pipeline.";
        if (!change.Field.StartsWith(step, StringComparison.Ordinal)) return change;
        var field = change.Field[step.Length..];
        var choices = field switch
        {
            "dropoutReason" => DropoutReasons,
            "rejectionReason" => RejectionReasons,
            _ => Steps.SelectMany(s => s.Questions).FirstOrDefault(q => q.Field == field)?.Choices,
        };
        string? Said(string? value) => value switch { "true" => "Yes", "false" => "No", _ => choices?.FirstOrDefault(c => c.Id == value)?.Name ?? value };
        return new(FieldNames.GetValueOrDefault(field, field), Said(change.From), Said(change.To));
    }

    /// <summary>
    /// What is recorded, one line for each step that has something: "Outreach: Contacted
    /// (2026-11-02), Meeting scheduled (2026-11-09)".
    /// </summary>
    public static IReadOnlyList<string> Describe(string? json)
    {
        var fields = Read(json);
        var lines = new List<string>();
        foreach (var step in Steps)
        {
            var answers = new List<string>();
            foreach (var question in step.Questions)
            {
                if (question.Choices.FirstOrDefault(c => c.Id == fields.GetValueOrDefault(question.Field)) is not { } choice) continue;
                var day = question.DayField == null ? null : fields.GetValueOrDefault(question.DayField);
                answers.Add(string.IsNullOrEmpty(day) ? choice.Name : $"{choice.Name} ({day})");
            }
            if (answers.Count > 0) lines.Add($"{step.Name}: {string.Join(", ", answers)}");
        }
        return lines;
    }

    /// <summary>
    /// The newest day on which the tracker says that somebody reached them, tried to, or met them, and which of these; null
    /// when it names none up to <paramref name="today"/>. When our contract went to them is told by <see cref="Contract"/>.
    /// </summary>
    public static (DateOnly Day, string How, bool Reached)? LastContact(string? json, DateOnly today)
    {
        var fields = Read(json);
        (DateOnly Day, string How, bool Reached)? On(string field, string how, bool reached = true) => DayIn(fields, field) is DateOnly day && day <= today ? (day, how, reached) : null;
        return new[]
        {
            fields.GetValueOrDefault("meetingAttended") == "true" && !IsFollowUp(fields) ? On("meetingDate", "they came to the meeting") : null,
            fields.GetValueOrDefault("outreachStatus") switch { "contacted" => On("outreachDate", "reached"), "attempted_no_answer" => On("outreachDate", "tried, nobody answered", false), _ => null },
        }.MaxBy(c => c?.Day);
    }

    /// <param name="Sent">The day it went to them, where that was written down.</param>
    public sealed record TrackedContract(DateOnly? Sent, bool Signed, DateOnly? SignedOn);

    /// <summary>What the tracker says of our contract with them; null when it says of none, or that they did not sign it.</summary>
    public static TrackedContract? Contract(string? json) =>
        Read(json) is var fields && fields.GetValueOrDefault("contractStatus") == "yes" && fields.GetValueOrDefault("contractSigned") != "no"
            ? new(DayIn(fields, "contractSentDate"), fields.GetValueOrDefault("contractSigned") == "yes", DayIn(fields, "signatureDate")) : null;

    /// <summary>Whether the tracker says that they did not sign our contract, which its page calls declined, and the day it had gone to them, where that was written down.</summary>
    public static bool NotSigned(string? json, out DateOnly? sent)
    {
        var fields = Read(json);
        sent = DayIn(fields, "contractSentDate");
        return fields.GetValueOrDefault("contractSigned") == "no";
    }

    /// <summary>The day to get in touch again, which the tracker keeps in the field of the meeting.</summary>
    public static DateOnly? FollowUpDay(string? json) => Read(json) is var fields && IsFollowUp(fields) ? DayIn(fields, "meetingDate") : null;

    private static bool IsFollowUp(Dictionary<string, string> fields) => fields.GetValueOrDefault("contactOutcome") == "follow_up";

    private static DateOnly? DayIn(Dictionary<string, string> fields, string field) =>
        fields.GetValueOrDefault(field) is { Length: >= 10 } text && DateOnly.TryParseExact(text[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>
    /// Why the lead was lost, as its page says it; null while it is not lost, or when nobody
    /// recorded why.
    /// </summary>
    public static string? LossReason(string? json)
    {
        var lost = LeadStatusDerivation.DeriveStage(LeadStatusDerivation.ParsePipeline(json));
        if (!lost.Terminal) return null;
        var fields = Read(json);
        var ours = lost.Stage == LeadStatusDerivation.Stage.Unqualified;
        var (code, typed, reasons) = ours
            ? (fields.GetValueOrDefault("rejectionReason"), fields.GetValueOrDefault("rejectionReasonOther"), RejectionReasons)
            : (fields.GetValueOrDefault("dropoutReason"), fields.GetValueOrDefault("dropoutReasonOther"), DropoutReasons);
        return code == "other" && !string.IsNullOrWhiteSpace(typed) ? typed.Trim() : reasons.FirstOrDefault(r => r.Id == code)?.Name;
    }

    /// <summary>The stored fields as text, an unset one empty; none for anything that is not a JSON object.</summary>
    private static Dictionary<string, string> Read(string? json)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json)) return fields;
        try
        {
            // Through UTF-8 with replacement, as LeadPhases reads it.
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetBytes(json));
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return fields;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                try
                {
                    fields[property.Name] = property.Value.ValueKind switch
                    {
                        JsonValueKind.String => property.Value.GetString()!,
                        JsonValueKind.True => "true",
                        JsonValueKind.False => "false",
                        _ => "",
                    };
                }
                catch (InvalidOperationException)
                {
                    // Half a surrogate pair (an emoji cut short): that answer is unreadable, not the others.
                }
            }
        }
        catch (JsonException)
        {
            fields.Clear();
        }
        // Leads from before "never paid" could be told from "not paid yet" (LeadStatusDerivation).
        if (!fields.ContainsKey("depositStatus") && fields.TryGetValue("depositPaid", out var paid))
            fields["depositStatus"] = paid == "true" ? "paid" : "pending";
        return fields;
    }
}
