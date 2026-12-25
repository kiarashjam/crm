using System.Text.Json.Serialization;
using ACI.Application.Common;

namespace ACI.Application.Services;

/// <summary>What Claude adds up about a past period: the figures of the recap email, and why leads and deals were lost.</summary>
public interface IAssistantFigures
{
    /// <summary>The recap email's figures beside those of the period before: the period that just ended, or the one that holds a day.</summary>
    Task<Result<RecapLook>> RecapAsync(Guid organizationId, Guid userId, RecapQuestion question, CancellationToken ct = default);

    /// <summary>The reasons recorded for the leads, or for the deals this person sees, that were lost in a period.</summary>
    Task<Result<LossReasons>> ReasonsAsync(Guid organizationId, Guid userId, ReasonsQuestion question, CancellationToken ct = default);
}

/// <param name="Every">day, week or month.</param>
/// <param name="From">Any day of the period asked for; left out, the one the last recap email was about.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecapQuestion(string? Every, string? From);

/// <param name="StillRunning">The period is not over, so its figures are not whole beside the ones before.</param>
/// <param name="OpenLeads">The open leads now, at each step.</param>
public sealed record RecapLook(
    string Every, DateOnly From, DateOnly To, DateOnly BeforeFrom, DateOnly BeforeTo, bool StillRunning,
    RecapSalesFigures? Sales, IReadOnlyList<LookGroup>? OpenLeads, RecapCount? NewMembers, RecapClubFigures? Club);

/// <param name="Of">leads or deals.</param>
/// <param name="GroupBy">month, owner or step; left out, no groups.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReasonsQuestion(string? Of, string? From, string? To, string? GroupBy);

/// <param name="Total">Everything lost in the period, with a reason or without.</param>
/// <param name="Items">The reasons, the most frequent first.</param>
/// <param name="Sum">What the lost deals were worth, by currency; never for leads.</param>
/// <param name="WithoutAmount">Lost deals that have no amount, which the sum leaves out.</param>
public sealed record LossReasons(
    string Of, DateTime From, DateTime? To, int Total, int WithoutReason, IReadOnlyList<LossReason> Items,
    IReadOnlyDictionary<string, decimal>? Sum, int? WithoutAmount, IReadOnlyList<LossGroup>? Groups, int MoreGroups);

/// <param name="ByUs">The workspace turned them down; otherwise they walked away.</param>
/// <param name="Said">What was typed beside it, the newest few.</param>
public sealed record LossReason(string Reason, bool ByUs, int Count, IReadOnlyList<string> Said);

/// <param name="Key">The month ("2026-11"), the owner's name or the step it was lost at.</param>
public sealed record LossGroup(string Key, int Count, int WithoutReason, IReadOnlyList<LossReason> Items);
