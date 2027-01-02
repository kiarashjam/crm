using System.Text.Json.Serialization;
using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <summary>
/// Puts tags on one record and takes tags off it, for Claude: by name, and leaving the others alone. The app's own
/// address for one record replaces all it carries.
/// </summary>
public interface IAssistantTags
{
    Task<Result<AssistantTagsAnswer>> ChangeAsync(Guid userId, Guid organizationId, AssistantTagsChange change, CancellationToken ct = default);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantTagsChange
{
    /// <summary>A lead, contact, company, deal or member.</summary>
    public AssistantRecordRef? Record { get; init; }

    /// <summary>Names of tags that the workspace has.</summary>
    public string[]? Add { get; init; }

    public string[]? Remove { get; init; }
}

/// <param name="Tags">All that the record carries now.</param>
/// <param name="Added">Those it did not carry before. Taking them off, and putting <paramref name="Removed"/> on, takes the change back.</param>
public sealed record AssistantTagsAnswer(AssistantRecordName Record, IReadOnlyList<string> Tags, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

/// <inheritdoc cref="IAssistantTags"/>
public sealed class AssistantTags : IAssistantTags
{
    private readonly ITagService _tags;
    private readonly IWorkspaceRecords _records;

    public AssistantTags(ITagService tags, IWorkspaceRecords records)
    {
        _tags = tags;
        _records = records;
    }

    public async Task<Result<AssistantTagsAnswer>> ChangeAsync(Guid userId, Guid organizationId, AssistantTagsChange change, CancellationToken ct = default)
    {
        var kind = change.Record?.Kind?.Trim().ToLowerInvariant() ?? "";
        if (!RecordTypes.WithFields.Contains(kind)) return DomainErrors.AssistantDoor.UnknownChoice("kind", kind, RecordTypes.WithFields.ToList());
        var id = change.Record!.Id;
        if (!(await _records.NamesAsync(kind, [id], userId, organizationId, ct)).TryGetValue(id, out var name)) return DomainErrors.AssistantDoor.NoSuchRecord;

        var known = await _tags.ListAsync(userId, organizationId, ct);
        Error? unknown = null;
        List<TagDto> Named(string[]? names) => (names ?? []).Select(asked =>
        {
            var tag = known.FirstOrDefault(t => MatchKeys.Fold(t.Name) == MatchKeys.Fold(asked));
            if (tag == null) unknown ??= DomainErrors.AssistantDoor.UnknownChoice("tag", asked ?? "", known.Select(t => t.Name).ToList());
            return tag;
        }).OfType<TagDto>().Distinct().ToList();
        var (add, remove) = (Named(change.Add), Named(change.Remove));
        if (unknown != null) return unknown;
        if (add.Count + remove.Count == 0) return DomainErrors.AssistantDoor.Unanswerable("Name a tag to put on, in \"add\", or to take off, in \"remove\".");

        var before = await _tags.RecordTagsAsync(userId, organizationId, kind, id, ct);
        if (before.IsFailure) return before.Error;
        var changed = await _tags.BulkAsync(userId, organizationId, new BulkTagRequest(kind, [id], Ids(add), Ids(remove)), ct);
        if (changed.IsFailure) return changed.Error;
        var after = await _tags.RecordTagsAsync(userId, organizationId, kind, id, ct);
        if (after.IsFailure) return after.Error;

        return new AssistantTagsAnswer(new AssistantRecordName(kind, id, name),
            Names(after.Value), Names(after.Value.Except(before.Value)), Names(before.Value.Except(after.Value)));

        static List<Guid> Ids(List<TagDto> tags) => tags.Select(t => t.Id).ToList();
        List<string> Names(IEnumerable<Guid> ids) => known.Where(t => ids.Contains(t.Id)).Select(t => t.Name).ToList();
    }
}
