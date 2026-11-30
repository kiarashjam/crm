using ACI.Application.DTOs;

namespace ACI.Application.Services;

/// <summary>
/// A club's catalogue of member interests: the "interests" multiple choice on members (and on
/// leads, so a lead's interests come along when they join), in four families.
/// </summary>
/// <remarks>
/// <para>
/// A club keeps its members' hobbies to find what they have in common, and to bring those who
/// share one together: a wine evening for the wine lovers, a golf day for the golfers. These
/// small circles of members who share something ("clubs within the club") are much of what
/// keeps people members. The catalogue is the one Pavillon 46 drew up for that, which suits a
/// private members' club in general; a club adds, renames or removes options as it likes.
/// </para>
/// <para>
/// Setting it up never takes anything away: an existing field keeps its options, families and
/// everything chosen in it, and only gets what it lacks (<see cref="Merge"/>).
/// </para>
/// </remarks>
public static class MemberInterests
{
    /// <summary>The field's key on members and on leads, the same on both so a lead's values are copied at conversion.</summary>
    public const string Key = "interests";

    public const string Label = "Interests";

    /// <summary>The catalogue, in the order it is shown.</summary>
    public static readonly IReadOnlyList<CustomFieldOptionGroupDto> Families = new[]
    {
        new CustomFieldOptionGroupDto("Sport & Wellness", new[]
        {
            "Golf", "Tennis & padel", "Horse riding", "Sailing & boating", "Skiing & mountain sports",
            "Wellness & spa", "Fitness & personal coaching", "Cycling",
        }),
        new CustomFieldOptionGroupDto("Lifestyle", new[]
        {
            "Wine", "Fine dining", "Cigars & spirits", "Fine watchmaking", "Classic & luxury cars",
            "Art & collecting", "Fashion & design",
        }),
        new CustomFieldOptionGroupDto("Culture & Travel", new[]
        {
            "Classical music & opera", "Luxury travel", "Hunting & fishing", "Family activities",
        }),
        new CustomFieldOptionGroupDto("Business & Engagement", new[]
        {
            "Networking & business", "Investment & wealth management", "Philanthropy", "Personal development",
            "Talks & conferences",
        }),
    };

    /// <summary>Every option of the catalogue, family after family.</summary>
    public static IReadOnlyList<string> Options { get; } = Families.SelectMany(f => f.Options).ToList();

    /// <summary>What a field becomes with the catalogue added, and what that added.</summary>
    /// <param name="Options">The field's options: its own, then the catalogue's it lacked.</param>
    /// <param name="Groups">Its families: its own, then the catalogue's it lacked and has options for.</param>
    public sealed record Merged(
        List<string> Options,
        List<CustomFieldOptionGroupDto> Groups,
        List<string> OptionsAdded,
        List<string> FamiliesAdded,
        List<string> OptionsGrouped);

    /// <summary>
    /// A field's options and families with the catalogue added. An option the field has that is
    /// in the catalogue (ignoring case) keeps its spelling and, when it is in no family, goes into
    /// its catalogue family; an option already in a family stays there, so a club that moved one
    /// is not overruled by setting up again. A catalogue family is added only when it gets an
    /// option, and is the field's own when one has its name (ignoring case).
    /// </summary>
    public static Merged Merge(IReadOnlyList<string> options, IReadOnlyList<CustomFieldOptionGroupDto> groups)
    {
        var merged = options.ToList();
        var added = new List<string>();
        foreach (var option in Options)
        {
            if (merged.Contains(option, StringComparer.OrdinalIgnoreCase)) continue;
            merged.Add(option);
            added.Add(option);
        }

        var families = groups.Select(g => (g.Name, Options: g.Options.ToList())).ToList();
        var grouped = families.SelectMany(f => f.Options).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var familiesAdded = new List<string>();
        var regrouped = new List<string>();
        foreach (var family in Families)
        {
            var spelled = family.Options
                .Select(o => merged.First(m => string.Equals(m, o, StringComparison.OrdinalIgnoreCase)))
                .Where(o => !grouped.Contains(o))
                .ToList();
            if (spelled.Count == 0) continue;
            var index = families.FindIndex(f => string.Equals(f.Name, family.Name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                families.Add((family.Name, new List<string>()));
                familiesAdded.Add(family.Name);
                index = families.Count - 1;
            }
            families[index].Options.AddRange(spelled);
            regrouped.AddRange(spelled.Where(o => !added.Contains(o, StringComparer.Ordinal)));
            foreach (var option in spelled) grouped.Add(option);
        }

        // Each family in the field's order, as every family is kept.
        var result = CustomFieldOptionGroups.Follow(
            families.Select(f => new CustomFieldOptionGroupDto(f.Name, f.Options)).ToList(), merged);
        return new Merged(merged, result, added, familiesAdded, regrouped);
    }
}
