using System.Text.Json.Serialization;
using ACI.Application.Common;

namespace ACI.Application.Services;

/// <summary>
/// What Claude may look up about the club, one question at a time (<see cref="ClubQuestion.What"/>): the
/// answers of the club's own pages, shorter. Club records are read by anyone in the workspace while the
/// Club module is on, so they are here too, except where a question says otherwise.
/// </summary>
/// <remarks>
/// Never in an answer: what somebody was charged, paid or owes, what staff noted, why a member is at risk,
/// and how to reach anybody. What a seat or a space costs is on the club's price list and is here: whoever
/// books has to hear it first.
/// </remarks>
public interface IAssistantClub
{
    Task<Result<object>> LookAsync(Guid organizationId, Guid userId, ClubQuestion question, CancellationToken ct = default);
}

/// <summary>A question about the club. Each takes some of these; one it does not take is refused, never ignored.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ClubQuestion
{
    public string? What { get; init; }
    public Guid? Id { get; init; }

    /// <summary>A day of the workspace, or a moment (<see cref="LookInput.Period"/>).</summary>
    public string? From { get; init; }
    public string? To { get; init; }
    public string? Day { get; init; }

    public string? State { get; init; }
    public string? Stage { get; init; }

    /// <summary>A space, by its id or its name.</summary>
    public string? Space { get; init; }
    public Guid? Member { get; init; }
    public int? Minutes { get; init; }
    public int? People { get; init; }
    public int? Take { get; init; }
    public int? Page { get; init; }
}

/// <param name="Total">How many there are; <paramref name="Items"/> is one page of them.</param>
public record LookPage<T>(int Total, int Page, IReadOnlyList<T> Items)
{
    /// <summary>Of all of them, how many are in each state.</summary>
    public IReadOnlyList<LookGroup>? Groups { get; init; }

    /// <summary>The time that was looked at.</summary>
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
}

public sealed record LookGroup(string Key, int Count);

/// <param name="Seats">Null when there is no limit.</param>
/// <param name="Taken">Reserved, checked in, and seats held without a name.</param>
public sealed record ClubEventLook(
    Guid Id, string Name, string State, DateTime Starts, DateTime Ends, string? Location, string OpenTo,
    int? Seats, int Taken, int? SeatsLeft, int Waiting, decimal MemberPrice, decimal GuestPrice, string Currency);

/// <param name="Expected">How many are likely to come, from each member's own past: an estimate, only until the event is over.</param>
/// <param name="WithoutName">Of the seats taken, those held for nobody by name: they are not among <paramref name="Items"/>.</param>
/// <param name="Invited">How many members were invited.</param>
public sealed record ClubEventPeople(
    int Total, int Page, IReadOnlyList<ClubGuestLook> Items, ClubEventLook Event, string? About, decimal? Expected, int WithoutName, int Invited)
    : LookPage<ClubGuestLook>(Total, Page, Items);

/// <param name="Id">Their place on the guest list; none for somebody who was only invited.</param>
/// <param name="MemberId">None for a guest.</param>
/// <param name="WaitingPlace">1 is the next to get a seat.</param>
public sealed record ClubGuestLook(Guid? Id, string Name, Guid? MemberId, string State, string? BroughtBy, DateTime? Since, int? WaitingPlace);

/// <param name="Shared">Several bookings at a time, until it is full; otherwise one at a time.</param>
/// <param name="TakesBookings">False while the club has closed it.</param>
public sealed record ClubSpaceLook(
    Guid Id, string Name, string Kind, int Holds, bool Shared, bool TakesBookings, decimal Deposit, decimal NoShowFee, string Currency, string? About);

/// <param name="Deposit">What a booking charges to the member's house account.</param>
public sealed record ClubFreeLook(Guid SpaceId, string Space, string Kind, DateTime From, DateTime To, decimal Deposit, string Currency);

/// <param name="NotFree">The spaces with no such time, and why.</param>
public sealed record ClubFreePage(int Total, int Page, IReadOnlyList<ClubFreeLook> Items, int People, int Minutes, IReadOnlyList<ClubNotFree> NotFree)
    : LookPage<ClubFreeLook>(Total, Page, Items);

public sealed record ClubNotFree(Guid SpaceId, string Space, string Why);

/// <param name="Name">The member's or the guest's name; for a private event, what it is.</param>
public sealed record ClubBookingLook(
    Guid Id, Guid SpaceId, string Space, Guid? MemberId, string Name, Guid? PrivateEventId, int People, DateTime Starts, DateTime Ends,
    string State, string? MadeBy, DateTime Made, Guid Version);

/// <param name="Ends">The day it ends; <paramref name="EndsAtUtc"/> is the same to the instant, as a change of its stage names it.</param>
public sealed record ClubRenewalLook(
    Guid MemberId, string Name, string Tier, string MemberState, string Source, Guid? SubscriptionId, string? Subscription,
    DateOnly Ends, DateTime EndsAtUtc, int DaysLeft, string Stage, bool SetByHand, string? Owner, DateTime? LastContact, Guid? Version);
