using System.Text.Json.Serialization;
using ACI.Application.Common;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <summary>
/// What Claude may look up about the club, one question at a time (<see cref="ClubQuestion.What"/>): the
/// answers of the club's own pages, shorter. Club records are read by anyone in the workspace while the
/// Club module is on, so they are here too, except where a question says otherwise.
/// </summary>
/// <remarks>
/// Never in an answer: what somebody was charged, paid or owes, what staff noted, why a member is at risk,
/// and how to reach anybody. Where silence would be taken for "none", as with a guest's e-mail, a company's fee
/// or a private event's menu, it is said that the app has one. What a seat or a space costs is on the club's
/// price list and is here: whoever books has to hear it first. Where a list leads to work, it says whether this person may do it.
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

    /// <summary>A day as in <see cref="From"/>: who has not been here since then.</summary>
    public string? Since { get; init; }

    public string? State { get; init; }
    public string? Stage { get; init; }

    /// <summary>Of bookings: those that were cancelled from <see cref="From"/> to <see cref="To"/>, whenever they were for, the last one first.</summary>
    public bool? Cancelled { get; init; }

    /// <summary>A space, by its id, its name or a part of it: "terrace" for the Lake terrace, "court" for all of them.</summary>
    public string? Space { get; init; }
    public Guid? Member { get; init; }

    /// <summary>An interest members share, by its name: who is in it.</summary>
    public string? Circle { get; init; }
    public int? Minutes { get; init; }
    public int? People { get; init; }
    public int? Take { get; init; }
    public int? Page { get; init; }
}

/// <param name="Total">How many there are; <paramref name="Items"/> is one page of them.</param>
public record LookPage<T>(int Total, int Page, IReadOnlyList<T> Items)
{
    /// <summary>Of all of them, how many are in each state, or for visits at each venue: the fifty most frequent.</summary>
    public IReadOnlyList<LookGroup>? Groups { get; init; }

    /// <summary>How many venues there are beyond those.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? MoreGroups { get; init; }

    /// <summary>The time that was looked at.</summary>
    public DateTime? From { get; init; }
    public DateTime? To { get; init; }
}

public sealed record LookGroup(string Key, int Count);

/// <param name="Seats">Null when there is no limit.</param>
/// <param name="Taken">Reserved, checked in, and seats held without a name.</param>
/// <param name="LocationHolds">Only of one event: how many people the space it is in holds, whatever its seats say; none when no space of the club has that name.</param>
public sealed record ClubEventLook(
    Guid Id, string Name, string State, DateTime Starts, DateTime Ends, string? Location, string OpenTo,
    int? Seats, int Taken, int? SeatsLeft, int Waiting, decimal MemberPrice, decimal GuestPrice, string Currency,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? LocationHolds = null);

/// <param name="Expected">How many are likely to come, from each member's own past: an estimate, only until the event is over.</param>
/// <param name="WithoutName">Of the seats taken, those held for nobody by name: they are not among <paramref name="Items"/>.</param>
/// <param name="Invited">How many members were invited.</param>
/// <param name="TellsThem">Whether the app can write to whoever gets a seat. If not, nobody hears of it unless somebody of the club tells them.</param>
public sealed record ClubEventPeople(
    int Total, int Page, IReadOnlyList<ClubGuestLook> Items, ClubEventLook Event, string? About, decimal? Expected, int WithoutName, int Invited, bool TellsThem)
    : LookPage<ClubGuestLook>(Total, Page, Items);

/// <param name="Id">Their place on the guest list; none for somebody who was only invited.</param>
/// <param name="MemberId">None for a guest.</param>
/// <param name="BroughtById">The member who brings a guest.</param>
/// <param name="WaitingPlace">1 is the next to get a seat.</param>
/// <param name="Reachable">For a guest: whether the event's page says how to write to them. The app tells nobody of a seat without that.</param>
public sealed record ClubGuestLook(Guid? Id, string Name, Guid? MemberId, string State, string? BroughtBy, Guid? BroughtById, DateTime? Since, int? WaitingPlace, bool? Reachable = null)
{
    /// <summary>When a place was given back, and who entered it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public DateTime? CancelledAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? CancelledBy { get; init; }

    public static ClubGuestLook Of(EventRegistrationDto r) => new ClubGuestLook(r.Id, r.MemberName, r.MemberId, LookInput.Plain(r.Status), r.HostName, r.HostMemberId, r.RsvpAtUtc, r.WaitlistPosition,
        r.MemberId == null ? !string.IsNullOrWhiteSpace(r.Email) : null).GivenBack(r);

    /// <summary>A place that is taken again keeps when it was once given back, which says nothing about now.</summary>
    public ClubGuestLook GivenBack(EventRegistrationDto? place) =>
        place?.Status == RegistrationStatuses.Cancelled ? this with { CancelledAt = place.CancelledAtUtc, CancelledBy = place.CancelledByName } : this;
}

/// <param name="Shared">Several bookings at a time, until it is full; otherwise one at a time.</param>
/// <param name="TakesBookings">False while the club has closed it.</param>
public sealed record ClubSpaceLook(
    Guid Id, string Name, string Kind, int Holds, bool Shared, bool TakesBookings, decimal Deposit, decimal NoShowFee, string Currency, string? About);

/// <param name="Before">Who leaves when it gets free; empty when it was free before that too.</param>
/// <param name="After">Who comes when it is no longer free; empty when it is free after that too, or nobody asked about later.</param>
/// <param name="Taken">Of a space that several share: how many people are there at the busiest moment of this time.</param>
/// <param name="Deposit">What a booking charges to the member's house account.</param>
public sealed record ClubFreeLook(
    Guid SpaceId, string Space, string Kind, DateTime From, DateTime To, IReadOnlyList<ClubHeldLook> Before, IReadOnlyList<ClubHeldLook> After,
    int Holds, int? Taken, int? SeatsLeft, decimal Deposit, string Currency);

/// <param name="Name">The member's or the guest's name; for a private event, what it is.</param>
public sealed record ClubHeldLook(string Name, int People, DateTime From, DateTime To, string State)
{
    public static ClubHeldLook Of(SpaceHeld b) => new(b.Name, b.People, b.FromUtc, b.ToUtc, LookInput.Plain(b.Status));
}

/// <param name="NotFree">The spaces with no such time, and why.</param>
public sealed record ClubFreePage(int Total, int Page, IReadOnlyList<ClubFreeLook> Items, int People, int Minutes, IReadOnlyList<ClubNotFree> NotFree)
    : LookPage<ClubFreeLook>(Total, Page, Items);

public sealed record ClubNotFree(Guid SpaceId, string Space, string Why);

/// <param name="Name">The member's or the guest's name; for a private event, what it is.</param>
/// <param name="People">For a private event how many are expected at it, in all its spaces together.</param>
/// <param name="CancelledBy">The name as it was kept, with "(Claude)" or "(member portal)" behind it; null where none was kept.</param>
public sealed record ClubBookingLook(
    Guid Id, Guid SpaceId, string Space, Guid? MemberId, string Name, Guid? PrivateEventId, int People, DateTime Starts, DateTime Ends,
    string State, string? MadeBy, DateTime Made, DateTime? CancelledAt, string? CancelledBy, Guid Version)
{
    public static ClubBookingLook Of(ReservationDto b) => new(
        b.Id, b.ResourceId, b.ResourceName, b.MemberId, b.MemberName, b.PrivateEventId, b.PartySize, b.StartAtUtc, b.EndAtUtc,
        LookInput.Plain(b.Status), b.CreatedByName, b.CreatedAtUtc, b.CancelledAtUtc, b.CancelledByName, b.Version);
}

/// <param name="MayChange">Whether this person makes and changes bookings.</param>
/// <param name="Days">Each day with a booking or an event, when at most a month was asked for: all bookings, whatever state was asked for.</param>
/// <param name="DaysHaveAll">Always true. Before there was this field, they had only the bookings in the state that was asked for.</param>
public sealed record ClubBookingPage(int Total, int Page, IReadOnlyList<ClubBookingLook> Items, bool MayChange, IReadOnlyList<ClubDayLook>? Days, bool DaysHaveAll = true) : LookPage<ClubBookingLook>(Total, Page, Items);

/// <summary>How many people come on a day, for the kitchen. Bookings that were called off or not kept are left out.</summary>
/// <param name="Morning">People at the club's tables (the spaces for dining) from before 11:00; <paramref name="Lunch"/> from then on, <paramref name="Dinner"/> from 16:00.</param>
/// <param name="NotConfirmed">How many of these sit at a table that nobody has confirmed yet.</param>
/// <param name="Elsewhere">People in the other spaces, by their kind.</param>
/// <param name="Events">What the club or somebody who hires it has on that day. Its guests are in none of the numbers.</param>
public sealed record ClubDayLook(DateOnly Day, int Morning, int Lunch, int Dinner, int NotConfirmed, IReadOnlyList<LookGroup> Elsewhere, IReadOnlyList<ClubDayEventLook> Events);

/// <param name="People">The seats taken; for a private event, how many are expected.</param>
public sealed record ClubDayEventLook(string Name, DateTime Starts, DateTime Ends, int People, int Waiting, bool Private, string State);

/// <summary>A visit that was just written down, or taken back.</summary>
public sealed record ClubCheckInLook(Guid Id, Guid MemberId, string Name, string Venue, DateTime When, int Guests, int Points)
{
    public static ClubCheckInLook Of(VisitDto v) => new(v.Id, v.MemberId, v.MemberName, v.Venue, v.VisitedAtUtc, v.GuestCount, v.PointsAwarded);
}

/// <param name="Ends">The day it ends; <paramref name="EndsAtUtc"/> is the same to the instant, as a change of its stage names it.</param>
/// <param name="RenewedUntil">The new end of a membership that was renewed. Its card keeps the old one.</param>
/// <param name="MarkedBy">Who set this stage by hand, at <paramref name="MarkedAt"/>. Nobody where the records say it, whatever was marked before.</param>
/// <param name="LastContactIs">What the last contact was, in words: a mark on the board does not say how they were in touch.</param>
/// <param name="RemarkWritten">Whether something is written on the card. What it says stands only on the board.</param>
public sealed record ClubRenewalLook(
    Guid MemberId, string Name, string Tier, string MemberState, string Source, Guid? SubscriptionId, string? Subscription,
    DateOnly Ends, DateTime EndsAtUtc, int DaysLeft, DateOnly? RenewedUntil, string Stage, bool SetByHand, string? MarkedBy, DateTime? MarkedAt,
    string? Owner, DateTime? LastContact, string? LastContactIs, bool RemarkWritten, Guid? Version);

/// <param name="Level">At risk or Watch: how sure the club's own score is. Why is not said here.</param>
/// <param name="LastVisit">None for somebody who never came.</param>
/// <param name="CameSince">The events and bookings they came to on later days, which are no visits: "3 times, last: Concert (event), 2026-12-19".</param>
/// <param name="Renews">The day, or "no, it ends on …" when it was marked as not renewing; within 30 days with how soon: "2027-01-12, in 18 days".</param>
public sealed record ClubAtRiskLook(Guid MemberId, string Name, string Level, string Tier, DateTime? LastVisit, string? CameSince, string Renews);

/// <param name="LastVisit">None for somebody who never came.</param>
/// <param name="CameSince">As in <see cref="ClubAtRiskLook"/>, and so is <paramref name="Renews"/>.</param>
public sealed record ClubNotSeenLook(Guid MemberId, string Name, string Tier, DateOnly Joined, DateTime? LastVisit, string? CameSince, string Renews);

public sealed record ClubAnniversaryLook(Guid MemberId, string Name, string Tier, DateOnly On, int Years);

/// <param name="Decided">When it was approved, rejected or put on the waiting list. None once it was opened again.</param>
/// <param name="WaitingDays">While nobody has decided: for how many days.</param>
/// <param name="FromOutside">The applicant filled it in: the name is their own typing.</param>
public sealed record ClubApplicationLook(
    Guid Id, string Name, string Tier, string State, DateTime Submitted, DateTime? Decided, int? WaitingDays,
    string? Proposer, string? Seconder, string? ReferredBy, Guid? LeadId, Guid? ContactId, Guid? MemberId, bool FromOutside);

/// <param name="ToDecide">How many of the time that was asked about wait for a decision, whatever state was asked for.</param>
/// <param name="MayDecide">Whether this person decides on them.</param>
public sealed record ClubApplicationPage(int Total, int Page, IReadOnlyList<ClubApplicationLook> Items, int ToDecide, bool MayDecide)
    : LookPage<ClubApplicationLook>(Total, Page, Items);

/// <param name="Guests">How many people they brought.</param>
public sealed record ClubVisitLook(Guid MemberId, string Name, string Tier, string Venue, DateTime When, int Guests);

/// <param name="CameSince">Only for one member, and as in <see cref="ClubAtRiskLook"/>, or that there was none: the last visit need not be when they were last here.</param>
public sealed record ClubVisitPage(
    int Total, int Page, IReadOnlyList<ClubVisitLook> Items, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CameSince) : LookPage<ClubVisitLook>(Total, Page, Items);

/// <param name="CameSince">As in <see cref="ClubAtRiskLook"/>.</param>
public sealed record ClubCircleMemberLook(Guid MemberId, string Name, string Tier, DateTime? LastVisit, string? CameSince);

/// <param name="Ends">The day it ends, and renews when <paramref name="Renews"/>; of one that was ended before, the day it was.</param>
/// <param name="FeeEntered">Whether a fee is entered for it. How much stays in the app, on the company's page.</param>
/// <param name="WhyWritten">Whether that page says why it does not renew.</param>
/// <param name="RemarkWritten">Whether it has notes. No page of the app shows them.</param>
public sealed record ClubCompanyMembershipLook(
    Guid Id, Guid CompanyId, string Company, string Name, string State, int Seats, int SeatsTaken, IReadOnlyList<ClubSeatLook> Members,
    DateOnly Since, DateOnly Ends, bool Renews, bool FeeEntered, bool WhyWritten, bool RemarkWritten);

public sealed record ClubSeatLook(Guid MemberId, string Name);

/// <param name="For">The company or the person who hires the club.</param>
/// <param name="People">How many are expected; <paramref name="Named"/> are on the guest list, <paramref name="Arrived"/> have been let in.</param>
/// <param name="Holds">How many people its spaces hold together; none while it has no space. <paramref name="HoldsInOne"/>: the largest of them.</param>
/// <param name="MenuEntered">Whether anything stands under menu and services; what, and for how much, stays in the app.</param>
/// <param name="DepositAsked">Whether a deposit was put on the client's account.</param>
/// <param name="RemarkWritten">Whether staff wrote a remark about it.</param>
public sealed record ClubPrivateEventLook(
    Guid Id, string Title, string State, DateTime Starts, DateTime Ends, string? For, Guid? CompanyId, Guid? ContactId, int People,
    IReadOnlyList<string> Spaces, int Named, int Arrived, int? Holds, int? HoldsInOne, bool MenuEntered, bool DepositAsked, bool RemarkWritten);

/// <param name="MayChange">Whether this person makes, confirms and cancels private events.</param>
public sealed record ClubPrivateEventPage(int Total, int Page, IReadOnlyList<ClubPrivateEventLook> Items, bool MayChange) : LookPage<ClubPrivateEventLook>(Total, Page, Items);

/// <param name="Start">How many were members when the period began, <paramref name="End"/> when it ended, or now.</param>
/// <param name="BeginLater">Those whose membership has not begun, by the day it does.</param>
/// <param name="Members">Everybody now, by state.</param>
/// <param name="ActiveByTier">Of the active ones now, how many are in each tier.</param>
/// <param name="LeftUnknownWhen">Members who left at a time nobody recorded: in no month.</param>
/// <param name="Events">How full the events of the period were, as the club's report says it.</param>
public sealed record ClubCountsLook(
    DateTime From, DateTime To, ClubMembersOn Start, ClubMembersOn End, IReadOnlyList<LookGroup> BeginLater, IReadOnlyList<LookGroup> Members, IReadOnlyList<LookGroup> ActiveByTier,
    IReadOnlyList<ClubMonthLook> Months, int LeftUnknownWhen, ClubEventRatesDto Events, ClubVisitFiguresDto Visits);

/// <param name="Members">Who had joined and not left, a paused membership too. Which were paused on a day that is over nobody recorded.</param>
/// <param name="PerhapsMore">Members who left at a time nobody recorded: they may still have been one.</param>
public sealed record ClubMembersOn(DateOnly Day, int Members, int PerhapsMore);

/// <param name="Left">Those who are no longer members now, in the month that became so.</param>
public sealed record ClubMonthLook(string Month, int Joined, int Left);
