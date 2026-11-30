using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <summary>
/// The families a select field's options are shown in (<see cref="CustomFieldDefinition.OptionGroupsJson"/>):
/// read, checked against the field's options, and kept in step when the options change.
/// </summary>
/// <remarks>
/// A family only changes how the options are shown. A value is still the option itself, so
/// nothing that reads values (filters, audiences, imports, automations) knows about families.
/// Each family's options are kept in the field's own order, so the field's order is the one
/// order there is and a family never needs sorting of its own.
/// </remarks>
public static class CustomFieldOptionGroups
{
    /// <summary>Most families a field has: a page of headings, not a second list to scroll.</summary>
    public const int MaxGroups = 20;

    public const int MaxNameLength = 60;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The field's families, in order; empty for none, or for JSON that cannot be read.</summary>
    public static List<CustomFieldOptionGroupDto> Read(CustomFieldDefinition field)
    {
        if (string.IsNullOrWhiteSpace(field.OptionGroupsJson)) return new List<CustomFieldOptionGroupDto>();
        try
        {
            return (JsonSerializer.Deserialize<List<CustomFieldOptionGroupDto?>>(field.OptionGroupsJson, Json) ?? new List<CustomFieldOptionGroupDto?>())
                .Where(g => g != null && !string.IsNullOrWhiteSpace(g.Name))
                .Select(g => new CustomFieldOptionGroupDto(g!.Name, (g.Options ?? Array.Empty<string>()).Where(o => o != null).ToList()))
                .ToList();
        }
        catch (JsonException)
        {
            // Families only arrange the options; a field whose families cannot be read shows its options as one list.
            return new List<CustomFieldOptionGroupDto>();
        }
    }

    /// <summary>Families as they are stored: null for none.</summary>
    public static string? Write(IReadOnlyList<CustomFieldOptionGroupDto> groups) =>
        groups.Count == 0 ? null : JsonSerializer.Serialize(groups, Json);

    /// <summary>
    /// Families someone sent, checked against the field's options: each named in 1 to 60
    /// characters, no two alike (ignoring case), 20 at most; every option one of the field's
    /// (matched ignoring case, kept as the field spells it) and in one family only. A family
    /// may be empty, so one just added can be saved before anything is put in it.
    /// </summary>
    public static Result<List<CustomFieldOptionGroupDto>> Clean(IEnumerable<CustomFieldOptionGroupDto?>? groups, IReadOnlyList<string> options)
    {
        var sent = (groups ?? Array.Empty<CustomFieldOptionGroupDto?>()).ToList();
        if (sent.Count > MaxGroups) return Fail($"A field can have at most {MaxGroups} families");

        var cleaned = new List<CustomFieldOptionGroupDto>();
        var placed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in sent)
        {
            var name = group?.Name?.Trim() ?? "";
            if (name.Length is 0 or > MaxNameLength) return Fail($"Each family needs a name of 1 to {MaxNameLength} characters");
            if (cleaned.Any(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)))
                return Fail($"Two families are called “{name}”; give each its own name");

            var members = new List<string>();
            foreach (var raw in group!.Options ?? Array.Empty<string>())
            {
                var text = raw?.Trim() ?? "";
                if (text.Length == 0) continue;
                var option = options.FirstOrDefault(o => string.Equals(o, text, StringComparison.OrdinalIgnoreCase));
                if (option == null) return Fail($"“{Clip(text)}” is not one of the field's options");
                if (placed.TryGetValue(option, out var other) && !string.Equals(other, name, StringComparison.OrdinalIgnoreCase))
                    return Fail($"“{option}” is in two families, {other} and {name}; put it in one");
                placed[option] = name;
                if (!members.Contains(option, StringComparer.Ordinal)) members.Add(option);
            }
            cleaned.Add(new CustomFieldOptionGroupDto(name, InFieldOrder(members, options)));
        }
        return Result.Success(cleaned);
    }

    /// <summary>
    /// The families kept in step with options that changed: an option still offered stays in its
    /// family (as it is spelled now), one no longer offered leaves it. The families stay, in order.
    /// </summary>
    /// <remarks>
    /// A renamed option is a new option to the field, so it starts in no family, the way a
    /// value chosen under the old name stays on the record under that name.
    /// </remarks>
    public static List<CustomFieldOptionGroupDto> Follow(IReadOnlyList<CustomFieldOptionGroupDto> groups, IReadOnlyList<string> options)
    {
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<CustomFieldOptionGroupDto>();
        foreach (var group in groups.Take(MaxGroups))
        {
            var members = group.Options
                .Select(o => options.FirstOrDefault(option => string.Equals(option, o?.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Where(o => o != null && placed.Add(o))
                .Select(o => o!)
                .ToList();
            kept.Add(new CustomFieldOptionGroupDto(group.Name, InFieldOrder(members, options)));
        }
        return kept;
    }

    /// <summary>
    /// The options as a page shows them: each family that has any, in order, then the options in
    /// no family (named null).
    /// </summary>
    public static List<(string? Name, IReadOnlyList<string> Options)> Sections(CustomFieldDefinition field)
    {
        var options = CustomFieldValues.Options(field);
        var groups = Follow(Read(field), options).Where(g => g.Options.Count > 0).ToList();
        var grouped = groups.SelectMany(g => g.Options).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var sections = groups.Select(g => ((string?)g.Name, g.Options)).ToList();
        var rest = options.Where(o => !grouped.Contains(o)).ToList();
        if (rest.Count > 0) sections.Add((null, rest));
        return sections;
    }

    private static List<string> InFieldOrder(IEnumerable<string> members, IReadOnlyList<string> options) =>
        members.OrderBy(m => IndexOf(options, m)).ToList();

    private static int IndexOf(IReadOnlyList<string> options, string option)
    {
        for (var i = 0; i < options.Count; i++)
            if (string.Equals(options[i], option, StringComparison.OrdinalIgnoreCase)) return i;
        return int.MaxValue;
    }

    private static Result<List<CustomFieldOptionGroupDto>> Fail(string why) =>
        Result.Failure<List<CustomFieldOptionGroupDto>>(DomainErrors.CustomField.InvalidFamilies(why));

    private static string Clip(string text) => text.Length <= 60 ? text : text[..60] + "…";
}
