using System.Text.Json;

namespace ACI.Application.DTOs;

/// <summary>
/// A custom field definition. Property names match the client's CustomFieldDef
/// (src/app/api/customFields.ts) so no client-side mapping is needed.
/// </summary>
/// <param name="DefaultValue">What a new record starts with, written as a value of the field is (see CustomFieldValues); null for none.</param>
/// <param name="Currency">A money field's currency.</param>
/// <param name="LinkEntityType">The kind of record a link field points at.</param>
/// <param name="OptionGroups">
/// The families a select field's options are shown in, in order; null when it has none. Each
/// option is in one family at most; the field's other options are shown after them.
/// </param>
public record CustomFieldDefinitionDto(
    Guid Id,
    string EntityType,
    string Key,
    string Label,
    string Type,
    IReadOnlyList<string>? Options,
    bool Required,
    int Order,
    JsonElement? DefaultValue = null,
    string? Currency = null,
    string? LinkEntityType = null,
    IReadOnlyList<CustomFieldOptionGroupDto>? OptionGroups = null);

/// <summary>One family of a select field's options: "Sport &amp; Wellness" with golf, tennis and the rest.</summary>
/// <param name="Name">1 to 60 characters, unique in the field (ignoring case).</param>
/// <param name="Options">Options of the field, in the field's order.</param>
public record CustomFieldOptionGroupDto(string Name, IReadOnlyList<string> Options);

/// <param name="OptionGroups">Families for the options (see <see cref="CustomFieldDefinitionDto"/>); null or empty for none.</param>
public record CreateCustomFieldRequest(
    string EntityType,
    string Label,
    string Type,
    IReadOnlyList<string>? Options,
    bool? Required,
    JsonElement? DefaultValue = null,
    string? Currency = null,
    string? LinkEntityType = null,
    IReadOnlyList<CustomFieldOptionGroupDto>? OptionGroups = null);

/// <summary>
/// A partial update: only the properties sent are changed. A default sent as null is taken off,
/// and so are families sent as null or empty. Options sent without families keep the families,
/// less any option no longer offered.
/// </summary>
public class UpdateCustomFieldRequest : Common.IMergePatchRequest
{
    public string? EntityType { get; set; }
    public string? Label { get; set; }
    public string? Type { get; set; }
    public IReadOnlyList<string>? Options { get; set; }
    public IReadOnlyList<CustomFieldOptionGroupDto>? OptionGroups { get; set; }
    public bool? Required { get; set; }
    public JsonElement? DefaultValue { get; set; }
    public string? Currency { get; set; }
    public string? LinkEntityType { get; set; }

    public ISet<string> NullsSent { get; } = new HashSet<string>(StringComparer.Ordinal);
}

/// <summary>The fields of one kind of record, in the order they are to be shown.</summary>
public record ReorderCustomFieldsRequest(string EntityType, IReadOnlyList<Guid> Ids);

/// <summary>A record's values, keyed by field key; see CustomFieldValues for how each kind is written. Null empties a field.</summary>
public record SaveCustomFieldValuesRequest(
    string EntityType,
    Guid RecordId,
    Dictionary<string, JsonElement> Values);

/// <summary>The records of one kind a list shows, whose values it wants for its columns.</summary>
public record CustomFieldValuesBatchRequest(string EntityType, IReadOnlyList<Guid> RecordIds);

/// <summary>What setting up member interests did (POST /api/custom-fields/presets/interests).</summary>
/// <param name="Changed">Something was added; false when every field already had the whole catalogue.</param>
/// <param name="Fields">The "interests" field of members, then of leads, as they are now.</param>
public record InterestsSetUpDto(bool Changed, IReadOnlyList<InterestsSetUpFieldDto> Fields);

/// <param name="EntityType">"member" or "lead".</param>
/// <param name="Created">The field was made now; otherwise it was there and was added to.</param>
/// <param name="OptionsAdded">Options of the catalogue it did not have.</param>
/// <param name="FamiliesAdded">Families it did not have.</param>
/// <param name="OptionsGrouped">Options it had in no family, put in their catalogue family now (new ones not counted).</param>
/// <param name="Field">The field as it is now.</param>
public record InterestsSetUpFieldDto(
    string EntityType,
    bool Created,
    IReadOnlyList<string> OptionsAdded,
    IReadOnlyList<string> FamiliesAdded,
    IReadOnlyList<string> OptionsGrouped,
    CustomFieldDefinitionDto Field);
