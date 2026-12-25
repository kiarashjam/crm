using System.Text.Json.Serialization;
using ACI.Application.Common;

namespace ACI.Application.Services;

/// <summary>
/// The team's deals and leads, and what there is to do on them, as Claude may look through them:
/// filtered, added up and grouped here, so a question about the whole year is one answer and not
/// every record.
/// </summary>
/// <remarks>
/// Everybody sees what they see on the pages, private deals included. A filter that names nothing
/// in this workspace is refused, because an empty list would read as "there is none".
/// </remarks>
public interface IAssistantWorkReads
{
    Task<Result<AssistantWorkList<AssistantDealRow>>> DealsAsync(Guid userId, Guid organizationId, AssistantDealQuery query, CancellationToken ct = default);

    Task<Result<AssistantWorkList<AssistantLeadRow>>> LeadsAsync(Guid userId, Guid organizationId, AssistantLeadQuery query, CancellationToken ct = default);

    /// <summary>One of the lists of <see cref="AssistantToDoQuery.What"/>, each an <see cref="AssistantWorkList{T}"/> with rows of its own.</summary>
    Task<Result<object>> ToDoAsync(Guid userId, Guid organizationId, AssistantToDoQuery query, CancellationToken ct = default);
}

/// <summary>One page of a list. The total, the sums and the groups are of everything the filters leave.</summary>
/// <param name="Items">Null when only groups were asked for.</param>
public sealed record AssistantWorkList<T>(int Total, int Page, IReadOnlyList<T>? Items)
{
    /// <summary>Which state it is about, which a question may leave open.</summary>
    public string? State { get; init; }

    /// <summary>Whose work it is, which a question may leave open: me, team, or the colleague's id.</summary>
    public string? Who { get; init; }

    /// <summary>How many of the total are given to nobody, and count as the work of whoever made them.</summary>
    public int? GivenToNobody { get; init; }

    /// <summary>Money by currency, never added across them.</summary>
    public IReadOnlyDictionary<string, decimal>? Sum { get; init; }

    /// <summary>How many have no amount, and so are in no sum.</summary>
    public int? WithoutAmount { get; init; }

    public IReadOnlyList<AssistantWorkGroup>? Groups { get; init; }

    /// <summary>How many groups there are beyond those in <see cref="Groups"/>.</summary>
    public int? MoreGroups { get; init; }

    /// <summary>Which day the months of <see cref="Groups"/> go by, when they are months.</summary>
    public string? MonthOf { get; init; }
}

/// <param name="Id">The colleague, stage, pipeline, company or tag the group is.</param>
public sealed record AssistantWorkGroup(string Key, int Count, IReadOnlyDictionary<string, decimal>? Sum = null, Guid? Id = null);

/// <summary>What every one of these lists takes.</summary>
public abstract record AssistantWorkQuery
{
    /// <summary>Each word has to be somewhere in the names, whatever its capitals and accents.</summary>
    public string? Words { get; init; }

    public int? Take { get; init; }

    public int? Page { get; init; }
}

/// <remarks>A filter spelt wrongly is refused: left out without a word, the answer would be about something else.</remarks>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantDealQuery : AssistantWorkQuery
{
    public IReadOnlyList<Guid>? Ids { get; init; }

    /// <summary>open, won, lost or all.</summary>
    public string? State { get; init; }

    /// <summary>me, nobody, or a colleague's id.</summary>
    public string? Owner { get; init; }

    /// <summary>A pipeline, a stage or a company, by id or by name.</summary>
    public string? Pipeline { get; init; }
    public string? Stage { get; init; }
    public string? Company { get; init; }

    public decimal? AmountFrom { get; init; }
    public decimal? AmountTo { get; init; }
    public DateOnly? ClosesFrom { get; init; }
    public DateOnly? ClosesTo { get; init; }
    public DateOnly? ClosedFrom { get; init; }
    public DateOnly? ClosedTo { get; init; }
    public DateOnly? CreatedFrom { get; init; }
    public DateOnly? CreatedTo { get; init; }

    /// <summary>Only deals nothing has happened to since that day, as the board counts it.</summary>
    public DateOnly? QuietSince { get; init; }

    public string? LossReason { get; init; }

    /// <summary>stage, pipeline, state, owner, company, loss_reason or month.</summary>
    public string? GroupBy { get; init; }

    /// <summary>closing, amount, newest, oldest or quiet.</summary>
    public string? Sort { get; init; }
}

/// <param name="Closes">The day it is expected to close.</param>
/// <param name="DaysInStage">Of an open deal; null when nobody wrote down when it came there.</param>
/// <param name="LastContact">The last call, meeting or e-mail on it.</param>
/// <param name="QuietSince">The last time anything happened to it.</param>
public sealed record AssistantDealRow(
    Guid Id, string Name, string? Company, string? Contact, decimal? Amount, string Currency, string? Stage, string? Pipeline, string State, string? Owner,
    DateOnly? Closes, DateOnly? ClosedOn, DateOnly Created, int? DaysInStage, DateOnly? LastContact, DateOnly QuietSince, string? LossReason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantLeadQuery : AssistantWorkQuery
{
    public IReadOnlyList<Guid>? Ids { get; init; }

    /// <summary>open, lost, converted or all.</summary>
    public string? State { get; init; }

    /// <summary>me, nobody, or a colleague's id.</summary>
    public string? Owner { get; init; }

    /// <summary>The workspace's own statuses and sources, by name.</summary>
    public IReadOnlyList<string>? Statuses { get; init; }
    public IReadOnlyList<string>? Sources { get; init; }

    /// <summary>Outreach, Meeting, Contract, Signature or Deposit.</summary>
    public IReadOnlyList<string>? Steps { get; init; }

    /// <summary>The days they came.</summary>
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }

    /// <summary>Only those who came before that day and whom nobody has spoken to since.</summary>
    public DateOnly? QuietSince { get; init; }

    /// <summary>Only those still waiting for a first answer.</summary>
    public bool? WaitingOnly { get; init; }

    public string? LossReason { get; init; }
    public string? Town { get; init; }

    /// <summary>A tag, by id or by name.</summary>
    public string? Tag { get; init; }

    /// <summary>status, source, owner, month, step, loss_reason, town or tag.</summary>
    public string? GroupBy { get; init; }

    /// <summary>newest, oldest, waiting_longest, score, name or last_contact.</summary>
    public string? Sort { get; init; }
}

/// <param name="Step">Where it is on the tracker; of a lost one, where it was lost.</param>
/// <param name="NextStep">What the tracker says to do next.</param>
/// <param name="WaitingDays">Since it came, while nobody has answered it.</param>
/// <param name="DoNotContact">They have asked not to be contacted, whatever there is to do next.</param>
public sealed record AssistantLeadRow(
    Guid Id, string Name, string? Company, string? Town, string State, string Status, string? Step, string? NextStep, string? Source, string? Owner,
    DateOnly Came, int? WaitingDays, DateOnly? LastContact, int? Score, string? LossReason, bool DoNotContact);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantToDoQuery : AssistantWorkQuery
{
    /// <summary>tasks, next_steps, meeting_requests, contracts_out or sequences.</summary>
    public string? What { get; init; }

    /// <summary>me, team, or a colleague's id. Left out, tasks and next steps are one's own and the others the team's.</summary>
    public string? Who { get; init; }

    /// <summary>The days tasks are due (of finished ones, were finished), meetings are asked for, or contracts were sent.</summary>
    public DateOnly? From { get; init; }
    public DateOnly? To { get; init; }

    /// <summary>Only tasks whose day has passed, or with false only the others.</summary>
    public bool? Late { get; init; }

    /// <summary>Of tasks: open, todo, in_progress, completed, cancelled or all.</summary>
    public string? Status { get; init; }

    /// <summary>Of tasks: none, low, medium or high.</summary>
    public string? Priority { get; init; }

    /// <summary>Only what is on this lead, deal, contact or company.</summary>
    public AssistantRecordRef? Record { get; init; }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AssistantRecordRef(string? Kind, Guid Id);

public sealed record AssistantRecordName(string Kind, Guid Id, string Name);

/// <param name="Due">The day, or the moment for a task that is due at a time of day.</param>
/// <param name="About">The lead, deal and contact it is on.</param>
/// <param name="Repeats">daily, weekly or monthly: finishing it makes the next one.</param>
public sealed record AssistantTaskRow(
    Guid Id, string Title, string Status, string Priority, string? Due, bool Late, string? Assignee, IReadOnlyList<AssistantRecordName> About,
    string? Repeats, DateOnly Created, DateOnly? Finished);

/// <param name="Id">The lead.</param>
/// <param name="Step">What kind of step it is, in two or three words.</param>
public sealed record AssistantNextStepRow(
    Guid Id, string Name, string? Company, string Status, string Step, string Action, string Because, string? Owner, DateOnly? LastContact, bool DoNotContact);

/// <param name="How">video, address, hotel, in person or phone.</param>
/// <param name="Place">What the person typed on the website.</param>
/// <param name="Past">Its time has passed: it can only be declined.</param>
public sealed record AssistantMeetingRequestRow(
    Guid Id, Guid LeadId, string Name, DateTime StartsAt, int? Minutes, string? How, string? Place, bool Past, DateOnly Asked, int WaitingDays, string? Owner);

/// <param name="WaitsFor">"them" to sign, or "us" to countersign.</param>
public sealed record AssistantContractRow(
    Guid Id, string Title, string Person, string WaitsFor, int WaitingDays, DateOnly? Sent, string? SentBy, Guid? LeadId, Guid? DealId);

/// <summary>Somebody to whom a sequence writes.</summary>
/// <param name="Status">active or paused.</param>
/// <param name="Step">Which of its <paramref name="Steps"/> comes next.</param>
/// <param name="Next">The day it comes; null while it is held.</param>
public sealed record AssistantSequenceRow(Guid Id, string Name, AssistantRecordName About, string Status, int Step, int Steps, DateOnly? Next, string? StartedBy);
