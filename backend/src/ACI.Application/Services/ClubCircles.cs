using System.Text.Json;
using ACI.Application.Common;

namespace ACI.Application.Services;

/// <summary>
/// "Clubs within the club": the members who share an interest. Each option of a member
/// multiselect field (the club's "Interests" unless another is named) is a circle: the current
/// members who hold it, who joined it lately, who is active at the club, and the events whose
/// invitations went to it.
/// </summary>
/// <remarks>
/// <para>
/// The club keeps its members' interests and hobbies to find what they have in common, so it can
/// bring the members who share one together at events: these groups are what keeps members.
/// Interests were recorded on each member and could be filtered on the Members list, but nothing
/// showed the groups themselves, how big each is, or whether the club ever did anything for them.
/// </para>
/// <para>
/// Everything is read from what is already kept: the field's options, the members' values (one
/// row per option chosen, dated when it was chosen), visits and door check-ins, and the audience
/// each event's invitation round kept. A round was for a circle when its audience has a condition
/// on the field that chooses the option, written as the Members list writes it
/// ("interests:any:Wine|Art" is for Wine and for Art; see <see cref="CircleAudience"/>).
/// </para>
/// </remarks>
public interface IClubCircles
{
    /// <summary>
    /// Every circle of the field, largest first, with how many current members have none of
    /// its options yet. A workspace without the field answers with <see cref="CirclesDto.FieldFound"/>
    /// false and no circles, so the page can say how to set it up.
    /// </summary>
    /// <param name="fieldKey">The member multiselect field; null or empty for "interests".</param>
    Task<Result<CirclesDto>> ListAsync(Guid organizationId, string? fieldKey, CancellationToken ct = default);

    /// <summary>One circle: its members and the events held for it. Not found for an option the field does not have.</summary>
    Task<Result<CircleDetailDto>> DetailAsync(Guid organizationId, string? fieldKey, string? option, CancellationToken ct = default);
}

/// <summary>The circles of one member field.</summary>
/// <param name="FieldKey">The field the circles are of: "interests" unless another was asked for.</param>
/// <param name="FieldLabel">Its name as Settings shows it; null when the workspace has no such field.</param>
/// <param name="FieldFound">Whether the workspace has the field, as a multiselect on members.</param>
/// <param name="CurrentMembers">The club's current members: active and not erased, as the Members list counts them.</param>
/// <param name="WithoutInterest">Of those, the ones with none of the field's options recorded yet.</param>
public sealed record CirclesDto(
    string FieldKey, string? FieldLabel, bool FieldFound, int CurrentMembers, int WithoutInterest, IReadOnlyList<CircleDto> Circles);

/// <summary>One circle: an option of the field and the members who hold it.</summary>
/// <param name="Name">The option, as the field writes it ("Wine").</param>
/// <param name="Family">The group of options it belongs to ("Lifestyle"); null while the field has no groups.</param>
/// <param name="Members">Current members who hold it.</param>
/// <param name="NewThisMonth">Of those, the ones who chose it in the last 30 days, or who joined the club in that time.</param>
/// <param name="Engaged">Of those, the ones checked in at an event or who visited the club in the last 90 days.</param>
/// <param name="EventsHeld">Events (not cancelled) one of whose invitation rounds was for this circle.</param>
public sealed record CircleDto(string Name, string? Family, int Members, int NewThisMonth, int Engaged, int EventsHeld);

/// <summary>One circle with its members and the events held for it.</summary>
/// <param name="Members">Its current members, by name.</param>
/// <param name="Events">The events held for it, newest first.</param>
public sealed record CircleDetailDto(
    string FieldKey, string FieldLabel, string Name, string? Family, int NewThisMonth, int Engaged,
    IReadOnlyList<CircleMemberDto> Members, IReadOnlyList<CircleEventDto> Events);

/// <summary>A member of a circle.</summary>
/// <param name="LastVisitAtUtc">Their latest visit to the club, if one was recorded.</param>
/// <param name="EventsAttended">Events they were checked in at that started in the last 6 months.</param>
public sealed record CircleMemberDto(Guid Id, string Name, string Tier, string Status, DateTime? LastVisitAtUtc, int EventsAttended);

/// <summary>An event held for a circle, counted over the members its rounds for the circle invited.</summary>
/// <param name="Invited">Members invited by the event's rounds for this circle.</param>
/// <param name="Coming">Of those, the ones who have or had a seat: expected, checked in, or a no-show.</param>
/// <param name="Attended">Of those, the ones checked in at the door.</param>
public sealed record CircleEventDto(Guid EventId, string Title, DateTime StartAtUtc, string Status, int Invited, int Coming, int Attended);

/// <summary>
/// Which circles an audience is for: the options of a field its conditions choose, read with the
/// Members list's own parser (FieldCondition), the way the audience itself is worked out.
/// </summary>
public static class CircleAudience
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The condition that chooses a circle's members, for an audience: "interests:any:Wine".</summary>
    public static string Condition(string fieldKey, string option) => $"{fieldKey}:any:{option}";

    /// <summary>
    /// The options of <paramref name="fieldKey"/> that an audience, as an invitation round keeps it
    /// (MemberAudienceFilter as JSON), chooses members by: "any" names each option a member may
    /// hold, "is" its first, "all" each one they must hold. "not", "none", "empty" and the like
    /// choose nobody by an option, so they are for no circle. Conditions of the saved view the
    /// audience started from count too, when the round kept them. An audience that cannot be read
    /// is for no circle. Options are compared ignoring case, as the field matches them.
    /// </summary>
    public static IReadOnlySet<string> OptionsChosen(string? audienceJson, string fieldKey)
    {
        var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(audienceJson)) return chosen;
        MemberAudienceFilter? audience;
        try
        {
            audience = JsonSerializer.Deserialize<MemberAudienceFilter>(audienceJson, Json);
        }
        catch (JsonException)
        {
            return chosen;
        }
        if (audience == null) return chosen;
        foreach (var raw in (audience.Fields ?? []).Concat(audience.View?.Fields ?? []))
        {
            if (FieldCondition.Parse(raw) is not { } condition || !string.Equals(condition.Key, fieldKey, StringComparison.Ordinal)) continue;
            var values = condition.Values;
            switch (condition.Op)
            {
                case "any" or "all":
                    chosen.UnionWith(values);
                    break;
                case "is" when values.Count > 0:
                    chosen.Add(values[0]);
                    break;
            }
        }
        return chosen;
    }
}
