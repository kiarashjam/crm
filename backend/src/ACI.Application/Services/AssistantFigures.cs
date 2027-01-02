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

    /// <summary>What one colleague did in a period, as far as this person sees it: the private deals of others are not in it.</summary>
    Task<Result<ColleagueLook>> ColleagueAsync(Guid organizationId, Guid userId, ColleagueQuestion question, CancellationToken ct = default);
}

/// <param name="Who">Their id; "me" or nothing for the person who asks.</param>
/// <param name="From">The first day; <paramref name="To"/> is the last one, and left out, until now.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ColleagueQuestion(string? Who, string? From, string? To);

/// <param name="Items">What there was, what counts most first. A sort without anything is left out.</param>
public sealed record ColleagueLook(LookNameDto Who, DateTime From, DateTime? To, IReadOnlyList<ColleagueDid> Items);

/// <param name="What">
/// deals_won and deals_lost: their deals that were closed. deals_moved, deals_opened, leads_added, leads_moved and leads_lost:
/// what they did themselves, each record counted once. calls, meetings, emails and notes: what they put down. tasks_finished.
/// </param>
/// <param name="Sum">What the deals are worth, by currency.</param>
/// <param name="Latest">The newest ten.</param>
/// <param name="Into">Of records that were moved: to which status or stage, how many and the first few by name.</param>
public sealed record ColleagueDid(string What, int Count, IReadOnlyDictionary<string, decimal>? Sum, IReadOnlyList<ColleagueDidRow> Latest, IReadOnlyList<ColleagueMoves>? Into = null);

public sealed record ColleagueMoves(string Key, int Count, IReadOnlyList<string> Names);

public sealed record ColleagueDidRow(DateTime When, string Kind, Guid Id, string Title, string? Detail);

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
/// <param name="WithoutReasonSum">What those without a reason were worth, as every sum here.</param>
/// <param name="WithoutAmount">Lost deals that have no amount, which the sums leave out.</param>
public sealed record LossReasons(
    string Of, DateTime From, DateTime? To, int Total, int WithoutReason, IReadOnlyList<LossReason> Items,
    IReadOnlyDictionary<string, decimal>? Sum, IReadOnlyDictionary<string, decimal>? WithoutReasonSum, int? WithoutAmount, IReadOnlyList<LossGroup>? Groups, int MoreGroups);

/// <param name="ByUs">The workspace turned them down; otherwise they walked away.</param>
/// <param name="Said">What was typed beside it, the newest few.</param>
public sealed record LossReason(string Reason, bool ByUs, int Count, IReadOnlyDictionary<string, decimal>? Sum, IReadOnlyList<string> Said);

/// <param name="Key">The month ("2026-11"), the owner's name or the step it was lost at.</param>
/// <param name="Id">The owner's id, when the groups are by owner.</param>
public sealed record LossGroup(string Key, int Count, IReadOnlyDictionary<string, decimal>? Sum, int WithoutReason, IReadOnlyList<LossReason> Items, Guid? Id);
