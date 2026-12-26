using System.Text.Json.Serialization;
using ACI.Application.Common;

namespace ACI.Application.Services;

/// <summary>
/// Hands many leads to colleagues at once, for Claude: only who has them. The app's own way for many leads
/// (<see cref="ILeadOpsService.BulkUpdateAsync"/>) also changes where they came from.
/// </summary>
public interface IAssistantLeadOwners
{
    Task<Result<AssistantLeadOwnersAnswer>> ChangeAsync(Guid userId, Guid organizationId, AssistantLeadOwnersChange change, CancellationToken ct = default);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantLeadOwnersChange(IReadOnlyList<AssistantLeadsOf>? Groups);

/// <param name="To">The colleague these leads go to; null when they are to be given to nobody.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantLeadsOf([property: JsonRequired] Guid? To, IReadOnlyList<Guid>? Ids);

/// <param name="Changed">How many have somebody else now.</param>
/// <param name="Left">Those that were not handed over: gone, or a customer by now. One that was theirs already is neither here nor counted.</param>
/// <param name="Before">Who had the changed ones. Asking for these groups gives them back.</param>
public sealed record AssistantLeadOwnersAnswer(int Changed, IReadOnlyList<Guid> Left, IReadOnlyList<AssistantLeadsOf> Before);
