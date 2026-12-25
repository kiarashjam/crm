using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace ACI.Infrastructure.Services;

/// <summary>
/// The club's bookable resources and their bookings (see <see cref="IClubReservations"/> for
/// the rules).
/// </summary>
/// <remarks>
/// <para>
/// A booking change takes its resource's row first (its Version moves on every booking), and
/// the conflict check is made on the bookings as they stand after that read: of two bookings
/// of one slot at the same moment, the second is refused on saving, checked again on what the
/// first saved, and answered with the clash. On SQL Server the change, its deposit and its fee
/// are one transaction; the in-memory provider the HTTP tests run on has none, and the order of
/// the saves (the resource's row first) keeps a lost race from writing anything there.
/// </para>
/// <para>
/// Times in a refusal are said in the club's own time zone (Organization.TimeZone), as the
/// front desk reads them.
/// </para>
/// </remarks>
public sealed partial class ClubReservationService : IClubReservations
{
    private const int MaxName = 200;
    private const int MaxEmail = 320;
    private const int MaxPeople = 10_000;
    private const decimal MaxAmount = 1_000_000m;
    private const int Attempts = 4;
    private static readonly string[] DepositMethods = ["CardOnFile", "Cash", "Check", "Wire"];
    private static readonly CultureInfo Words = CultureInfo.GetCultureInfo("en-GB");

    /// <summary>What a club usually has to book: what the reservations page seeded on its first read before.</summary>
    private static readonly (string Name, string Kind, int Capacity)[] Usual =
    [
        ("Main Dining Room", "Dining", 40),
        ("Private Dining Room", "Dining", 12),
        ("Boardroom", "Meeting", 10),
        ("Spa Suite", "Spa", 1),
        ("Tennis Court", "Court", 4),
        ("Fitness Studio", "Studio", 12),
        ("Lounge", "Lounge", 20),
    ];

    private readonly AppDbContext _db;
    private readonly ICurrentUserService _user;
    private readonly IClubLedger _ledger;
    private readonly ILedgerReadObserver _reads;
    private readonly IAutomationEngine? _automations;

    public ClubReservationService(AppDbContext db, ICurrentUserService user, IClubLedger ledger, ILedgerReadObserver reads, IAutomationEngine? automations = null)
    {
        _db = db;
        _user = user;
        _ledger = ledger;
        _reads = reads;
        _automations = automations;
    }

    // ── resources ────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<ClubResourceDto>> ResourcesAsync(Guid? organizationId, CancellationToken ct = default) =>
        (await _db.ClubResources.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId)
            .OrderBy(r => r.SortOrder).ThenBy(r => r.Name)
            .ToListAsync(ct))
        .Select(ToDto).ToList();

    public async Task<Result<ClubResourceDto>> CreateResourceAsync(Guid? organizationId, ResourceWriteRequest request, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var resource = new ClubResource
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Currency = await CurrencyAsync(organizationId, ct),
            CreatedAtUtc = now,
            CreatedByUserId = _user.UserId,
            UpdatedAtUtc = now,
            EditVersion = Guid.NewGuid(),
        };
        if (Apply(resource, request, creating: true) is { } invalid) return invalid;
        _db.ClubResources.Add(resource);
        await _db.SaveChangesAsync(ct);
        return ToDto(resource);
    }

    public async Task<Result<ClubResourceDto>> UpdateResourceAsync(Guid? organizationId, Guid resourceId, ResourceWriteRequest request, Guid? expectedVersion, CancellationToken ct = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            var resource = await _db.ClubResources.FirstOrDefaultAsync(r => r.Id == resourceId && r.OrganizationId == organizationId, ct);
            if (resource == null) return DomainErrors.Reservation.ResourceNotFound;
            // The version the settings were read at, not the row's: a booking moves the row's
            // and leaves the settings as they were.
            if (expectedVersion != null && resource.EditVersion != expectedVersion) return DomainErrors.Reservation.ResourceChanged;
            if (Apply(resource, request, creating: false) is { } invalid)
            {
                Forget();
                return invalid;
            }
            resource.EditVersion = Guid.NewGuid();
            resource.UpdatedAtUtc = DateTime.UtcNow;
            try
            {
                await _db.SaveChangesAsync(ct);
                return ToDto(resource);
            }
            catch (DbUpdateConcurrencyException)
            {
                // A booking took the row meanwhile; the settings are checked again on what it left.
                _db.ChangeTracker.Clear();
                if (attempt >= Attempts) return DomainErrors.Reservation.ResourceChanged;
            }
        }
    }

    public async Task<Result> DeleteResourceAsync(Guid? organizationId, Guid resourceId, CancellationToken ct = default)
    {
        var resource = await _db.ClubResources.FirstOrDefaultAsync(r => r.Id == resourceId && r.OrganizationId == organizationId, ct);
        if (resource == null) return DomainErrors.Reservation.ResourceNotFound;
        if (await _db.ClubReservations.AnyAsync(r => r.OrganizationId == organizationId && r.ResourceId == resourceId, ct))
            return DomainErrors.Reservation.ResourceHasBookings;
        _db.ClubResources.Remove(resource);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            Forget();
            return DomainErrors.Reservation.ResourceChanged;
        }
        return Result.Success();
    }

    /// <remarks>
    /// The page used to seed these on its first read, a write on a GET that two screens opening
    /// at once could do twice. Now someone asks for them, and each has an id worked out from the
    /// workspace and its name, so a second request at the same moment adds nothing more.
    /// </remarks>
    public async Task<IReadOnlyList<ClubResourceDto>> AddUsualResourcesAsync(Guid? organizationId, CancellationToken ct = default)
    {
        if (!await _db.ClubResources.AnyAsync(r => r.OrganizationId == organizationId, ct))
        {
            var currency = await CurrencyAsync(organizationId, ct);
            var now = DateTime.UtcNow;
            var order = 0;
            foreach (var (name, kind, capacity) in Usual)
            {
                var id = new Guid(MD5.HashData(Encoding.UTF8.GetBytes($"club-resource:{organizationId}:{name}")));
                if (await _db.ClubResources.IgnoreQueryFilters().AnyAsync(r => r.Id == id, ct)) continue;
                _db.ClubResources.Add(new ClubResource
                {
                    Id = id,
                    OrganizationId = organizationId,
                    Name = name,
                    Kind = kind,
                    Capacity = capacity,
                    BookingMode = BookingModes.For(kind),
                    Currency = currency,
                    SortOrder = order++,
                    CreatedAtUtc = now,
                    CreatedByUserId = _user.UserId,
                    UpdatedAtUtc = now,
                    EditVersion = Guid.NewGuid(),
                });
            }
            try
            {
                await _db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ClubEventService.LostRace(ex))
            {
                // Someone else added them at the same moment.
                Forget();
            }
        }
        return await ResourcesAsync(organizationId, ct);
    }

    private static Error? Apply(ClubResource resource, ResourceWriteRequest request, bool creating)
    {
        if (creating || request.Name != null)
        {
            var name = (request.Name ?? "").Trim();
            if (name.Length == 0) return DomainErrors.Reservation.ResourceNameRequired;
            if (name.Length > MaxName) return DomainErrors.Reservation.TooLong("A name", MaxName);
            resource.Name = name;
        }
        if (creating || request.Kind != null)
        {
            var kind = (request.Kind ?? "").Trim();
            if (!ResourceKinds.All.Contains(kind)) return DomainErrors.Reservation.KindInvalid;
            resource.Kind = kind;
        }
        if (creating || request.Capacity != null)
        {
            if (request.Capacity is not (>= 1 and <= MaxPeople)) return DomainErrors.Reservation.CapacityInvalid;
            resource.Capacity = request.Capacity.Value;
        }
        if (request.Description != null)
        {
            var description = request.Description.Trim();
            if (description.Length > 1000) return DomainErrors.Reservation.TooLong("A description", 1000);
            resource.Description = description.Length == 0 ? null : description;
        }
        if (request.BookingMode != null)
        {
            var mode = request.BookingMode.Trim();
            if (!BookingModes.All.Contains(mode)) return DomainErrors.Reservation.ModeInvalid;
            resource.BookingMode = mode;
        }
        else if (creating) resource.BookingMode = BookingModes.For(resource.Kind);
        if (request.DepositAmount != null)
        {
            if (Amount(request.DepositAmount) is not { } deposit) return DomainErrors.Reservation.AmountInvalid;
            resource.DepositAmount = deposit;
        }
        if (request.NoShowFee != null)
        {
            if (Amount(request.NoShowFee) is not { } fee) return DomainErrors.Reservation.AmountInvalid;
            resource.NoShowFee = fee;
        }
        if (request.Active is { } active) resource.Active = active;
        if (request.MemberBooking != null)
        {
            // Whether members book it themselves in the member portal, and whether staff confirm it.
            var booking = request.MemberBooking.Trim().ToLowerInvariant();
            if (!MemberBookingModes.All.Contains(booking)) return DomainErrors.Reservation.MemberBookingInvalid;
            resource.MemberBooking = booking;
        }
        if (request.SortOrder is { } sort) resource.SortOrder = Math.Clamp(sort, 0, 10_000);
        return null;
    }

    // ── bookings ─────────────────────────────────────────────────────────────

    public async Task<IReadOnlyList<ReservationDto>> ReservationsAsync(Guid? organizationId, ReservationQuery query, CancellationToken ct = default)
    {
        var rows = await _db.ClubReservations.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId
                && (query.Id == null || r.Id == query.Id)
                && (query.MemberId == null || r.MemberId == query.MemberId)
                && (query.FromUtc == null || r.EndAtUtc > query.FromUtc)
                && (query.ToUtc == null || r.StartAtUtc < query.ToUtc)
                && (query.CancelledFromUtc == null || r.CancelledAtUtc >= query.CancelledFromUtc)
                && (query.CancelledToUtc == null || r.CancelledAtUtc < query.CancelledToUtc))
            .OrderBy(r => r.StartAtUtc).ThenBy(r => r.CreatedAtUtc)
            .ToListAsync(ct);
        var paid = await PaidAsync(rows.Where(r => r.DepositChargeId != null).Select(r => r.DepositChargeId!.Value).ToList(), ct);
        return rows.Select(r => ToDto(r, paid)).ToList();
    }

    public async Task<Result<ReservationDto>> CreateAsync(Guid? organizationId, ReservationWriteRequest request, bool mayHandleMoney, CancellationToken ct = default)
    {
        var made = await MakeAsync(organizationId, request, mayHandleMoney, ct);
        // The workspace's rules for a new booking, once it is committed: outside the booking's
        // own attempts, so nothing a rule does can make the booking be tried again.
        if (made.IsSuccess && _automations != null && organizationId is Guid org && _user.UserId is Guid actor)
        {
            var booking = made.Value;
            await _automations.DispatchAsync(AutomationCatalog.ReservationCreated,
                Created(org, actor, booking.Id, booking.MemberId, booking.MemberName, booking.MemberEmail, booking.ResourceName), ct);
        }
        return made;
    }

    private static AutomationEvent Created(Guid organizationId, Guid actor, Guid id, Guid? memberId, string name, string? email, string resource) => new(
        organizationId, actor, id.ToString(), $"{name}: {resource}", Email: email, MemberId: memberId, RecordId: id);

    public async Task<Result<Foreseen>> ForeseeCreateAsync(Guid? organizationId, ReservationWriteRequest request, bool mayHandleMoney, CancellationToken ct = default)
    {
        var read = await ReadAsync(organizationId, request, ct);
        if (!read.IsSuccess) return read.Error;
        var asked = read.Value;
        var resource = await _db.ClubResources.AsNoTracking().FirstOrDefaultAsync(r => r.Id == asked.ResourceId && r.OrganizationId == organizationId, ct);
        var drafted = await DraftAsync(organizationId, resource, asked, mayHandleMoney, ct);
        if (!drafted.IsSuccess) return drafted.Error;
        var booking = drafted.Value;
        return new Foreseen(booking, null, booking.Status)
        {
            Events = organizationId is Guid org && _user.UserId is Guid actor
                ? [(AutomationCatalog.ReservationCreated, Created(org, actor, booking.Id, booking.MemberId, booking.MemberName, booking.MemberEmail, booking.ResourceName))]
                : [],
            Also = booking is { DepositAmount: > 0, DepositWaived: false, MemberId: { } member } && asked.Deposit == "charge"
                ? [await _ledger.ForeseeChargeAsync(organizationId, member, booking.DepositAmount, ct)]
                : [],
        };
    }

    /// <summary>A new booking as it is asked for, before anything is known of the resource.</summary>
    private sealed record Asked(Guid Id, Guid ResourceId, Person Person, int Party, DateTime Start, DateTime End, string Status, string? Notes,
        string Deposit, string Method, string Reference, string WaiveReason, TimeZoneInfo Zone);

    private async Task<Result<Asked>> ReadAsync(Guid? organizationId, ReservationWriteRequest request, CancellationToken ct)
    {
        if (request.ResourceId is not Guid resourceId) return DomainErrors.Reservation.ResourceNotFound;
        var person = await PersonAsync(organizationId, request.MemberId, request.MemberName, request.MemberEmail, ct);
        if (!person.IsSuccess) return person.Error;
        var party = request.PartySize ?? 1;
        if (party is < 1 or > MaxPeople) return DomainErrors.Reservation.PartyInvalid;
        if (Times(ReadDate(request.StartAtUtc), ReadDate(request.EndAtUtc)) is not { } window) return DomainErrors.Reservation.TimesInvalid;
        var (start, end) = window;
        var status = (request.Status ?? "").Trim();
        if (status.Length == 0) status = ReservationStatuses.Pending;
        // A booking starts out held: pending, confirmed, or (taken at the door) checked in.
        if (!ReservationStatuses.All.Contains(status) || !ReservationStatuses.HoldsResource(status)) return DomainErrors.Reservation.StatusInvalid;
        if (Notes(request.Notes, out var notes) is { } badNotes) return badNotes;
        var option = (request.Deposit ?? "").Trim().ToLowerInvariant();
        if (option.Length == 0) option = "charge";
        if (option is not ("charge" or "paid" or "waive")) return DomainErrors.Reservation.DepositOptionInvalid;
        var method = (request.DepositMethod ?? "").Trim();
        var reference = (request.DepositReference ?? "").Trim();
        var waiveReason = (request.DepositReason ?? "").Trim();
        if (reference.Length > 200) return DomainErrors.Reservation.TooLong("A reference", 200);
        if (waiveReason.Length > 500) return DomainErrors.Reservation.TooLong("A reason", 500);
        return new Asked(Guid.NewGuid(), resourceId, person.Value, party, start, end, status, notes, option, method, reference, waiveReason, await ZoneAsync(organizationId, ct));
    }

    /// <summary>The booking as it is to be saved, held against the resource's others and with the deposit it asks; or why it cannot be.</summary>
    private async Task<Result<ClubReservation>> DraftAsync(Guid? organizationId, ClubResource? resource, Asked asked, bool mayHandleMoney, CancellationToken ct)
    {
        if (resource == null) return DomainErrors.Reservation.ResourceNotFound;
        if (!resource.Active) return DomainErrors.Reservation.ResourceInactive;
        if (await ClashAsync(organizationId, resource, null, asked.Start, asked.End, asked.Party, asked.Zone, ct) is { } clash) return clash;

        // A deposit holds a booking until the member comes, and is given back when they are
        // checked in. A booking made already checked in (a table taken at the door) has
        // nothing left to secure, and since only a later change of status gives a deposit
        // back, one charged here stayed on the member's account.
        var deposit = asked.Status == ReservationStatuses.CheckedIn ? 0m : resource.DepositAmount;
        var waived = false;
        if (deposit > 0)
        {
            if (asked.Deposit is "paid" or "waive" && !mayHandleMoney)
                return DomainErrors.Permission.Missing(MemberPermissions.ManageMoney, "record a deposit as paid or waive one");
            if (asked.Deposit == "waive")
            {
                if (asked.WaiveReason.Length == 0) return DomainErrors.Reservation.WaiveReasonRequired;
                waived = true;
            }
            else if (asked.Person.MemberId == null) return DomainErrors.Reservation.DepositNeedsMember;
            else if (asked.Deposit == "paid" && !DepositMethods.Contains(asked.Method)) return DomainErrors.Club.MethodInvalid;
        }

        var now = DateTime.UtcNow;
        return new ClubReservation
        {
            Id = asked.Id,
            OrganizationId = organizationId,
            ResourceId = resource.Id,
            ResourceName = resource.Name,
            MemberId = asked.Person.MemberId,
            MemberName = asked.Person.Name,
            MemberEmail = asked.Person.Email,
            PartySize = asked.Party,
            StartAtUtc = asked.Start,
            EndAtUtc = asked.End,
            Status = asked.Status,
            Notes = asked.Notes,
            DepositAmount = deposit,
            Currency = resource.Currency,
            DepositWaived = waived,
            DepositWaivedReason = waived ? asked.WaiveReason : null,
            DepositWaivedByName = waived ? Who() : null,
            CreatedAtUtc = now,
            CreatedByUserId = _user.UserId,
            CreatedByName = Who(),
            UpdatedAtUtc = now,
        };
    }

    private async Task<Result<ReservationDto>> MakeAsync(Guid? organizationId, ReservationWriteRequest request, bool mayHandleMoney, CancellationToken ct)
    {
        var read = await ReadAsync(organizationId, request, ct);
        if (!read.IsSuccess) return read.Error;
        var asked = read.Value;

        for (var attempt = 1; ; attempt++)
        {
            var transaction = await BeginAsync(ct);
            try
            {
                var resource = await _db.ClubResources.FirstOrDefaultAsync(r => r.Id == asked.ResourceId && r.OrganizationId == organizationId, ct);
                var drafted = await DraftAsync(organizationId, resource, asked, mayHandleMoney, ct);
                if (!drafted.IsSuccess) return Refuse(drafted.Error);
                var booking = drafted.Value;
                // The resource's row first: of two bookings of one slot, the second is refused on
                // saving and checked again on what the first saved.
                resource!.BookingsChangedAtUtc = DateTime.UtcNow;
                await _reads.ReadAsync("reservations", ct);
                await _db.SaveChangesAsync(ct);
                _db.ClubReservations.Add(booking);
                await _db.SaveChangesAsync(ct);

                if (booking.DepositAmount > 0 && !booking.DepositWaived)
                {
                    var charged = await _ledger.PostChargeAsync(organizationId, new PostChargeRequest
                    {
                        MemberId = booking.MemberId,
                        Kind = "Booking",
                        Description = Clip($"Deposit: {resource.Name}, {Span(asked.Start, asked.End, asked.Zone)}", 500),
                        Amount = booking.DepositAmount,
                    }, $"deposit:{booking.Id}", ct);
                    if (!charged.IsSuccess) return Refuse(charged.Error);
                    booking.DepositChargeId = charged.Value.Id;
                    if (asked.Deposit == "paid")
                    {
                        var payment = await _ledger.RecordPaymentAsync(organizationId, new RecordPaymentRequest
                        {
                            Amount = booking.DepositAmount,
                            Method = asked.Method,
                            Reference = asked.Reference.Length == 0 ? null : asked.Reference,
                            Notes = "Deposit taken at the desk",
                            ChargeId = charged.Value.Id,
                        }, $"deposit-payment:{booking.Id}", ct);
                        if (!payment.IsSuccess) return Refuse(payment.Error);
                        booking.DepositPaymentId = payment.Value.Id;
                    }
                    await _db.SaveChangesAsync(ct);
                }
                if (transaction != null) await transaction.CommitAsync(ct);
                var paid = await PaidAsync(booking.DepositChargeId is Guid c ? [c] : [], ct);
                return ToDto(booking, paid);
            }
            catch (Exception ex) when (ClubEventService.LostRace(ex))
            {
                _db.ChangeTracker.Clear();
                if (attempt >= Attempts) return DomainErrors.Reservation.ResourceChanged;
            }
            finally
            {
                if (transaction != null) await transaction.DisposeAsync();
            }
        }
    }

    public async Task<Result<ReservationDto>> UpdateAsync(Guid? organizationId, Guid reservationId, ReservationWriteRequest request, Guid? expectedVersion, CancellationToken ct = default)
    {
        if (request.PartySize is { } askedParty && askedParty is < 1 or > MaxPeople) return DomainErrors.Reservation.PartyInvalid;
        DateTime? askedStart = null, askedEnd = null;
        if (request.StartAtUtc != null && (askedStart = ReadDate(request.StartAtUtc)) == null) return DomainErrors.Reservation.TimesInvalid;
        if (request.EndAtUtc != null && (askedEnd = ReadDate(request.EndAtUtc)) == null) return DomainErrors.Reservation.TimesInvalid;
        var askedStatus = (request.Status ?? "").Trim();
        if (askedStatus.Length > 0 && !ReservationStatuses.All.Contains(askedStatus)) return DomainErrors.Reservation.StatusInvalid;
        string? notes = null;
        if (request.Notes != null && Notes(request.Notes, out notes) is { } badNotes) return badNotes;
        Result<Person>? person = null;
        if (request.MemberId != null || request.Guest == true)
        {
            person = await PersonAsync(organizationId, request.Guest == true ? null : request.MemberId, request.MemberName, request.MemberEmail, ct);
            if (!person.IsSuccess) return person.Error;
        }
        var zone = await ZoneAsync(organizationId, ct);

        for (var attempt = 1; ; attempt++)
        {
            var transaction = await BeginAsync(ct);
            try
            {
                var before = await _db.ClubReservations.AsNoTracking().FirstOrDefaultAsync(r => r.Id == reservationId && r.OrganizationId == organizationId, ct);
                if (before == null) return DomainErrors.Reservation.NotFound;
                // A private event's hold follows the event: moved, released and kept there, so the
                // event and its spaces never disagree.
                if (before.PrivateEventId != null) return DomainErrors.PrivateEvent.HoldIsTheEvents;
                if (expectedVersion != null && before.Version != expectedVersion) return DomainErrors.Reservation.Changed;

                var resourceId = request.ResourceId ?? before.ResourceId;
                var status = askedStatus.Length > 0 ? askedStatus : before.Status;
                if (status != before.Status && !CanMove(before.Status, status))
                    return DomainErrors.Reservation.CannotMove(before.Status, status);
                var start = askedStart ?? before.StartAtUtc;
                var end = askedEnd ?? before.EndAtUtc;
                if (Times(start, end) == null) return DomainErrors.Reservation.TimesInvalid;
                // A no-show posts the resource's fee and keeps the deposit, so it waits for the
                // booking's start, as an event's does: before that the member has missed nothing,
                // and a slip in the status list charged them for it.
                if (status == ReservationStatuses.NoShow && before.Status != ReservationStatuses.NoShow && DateTime.UtcNow < start)
                    return DomainErrors.Reservation.NotStarted;
                var party = request.PartySize ?? before.PartySize;
                var moved = resourceId != before.ResourceId || start != before.StartAtUtc || end != before.EndAtUtc || party > before.PartySize;
                var needsCheck = ReservationStatuses.HoldsResource(status) && (moved || !ReservationStatuses.HoldsResource(before.Status));

                // The resource's row before the booking's, so it is the first thing the save
                // writes: a booking that lost a race to another one writes nothing.
                ClubResource? resource = null;
                if (needsCheck || status == ReservationStatuses.NoShow)
                {
                    resource = await _db.ClubResources.FirstOrDefaultAsync(r => r.Id == resourceId && r.OrganizationId == organizationId, ct);
                    // A booking moved from a document can name a resource that did not come over.
                    // Its time cannot be checked against one, but a no-show needs it only for the
                    // fee, and with no resource there is none to post.
                    if (resource == null && needsCheck) return DomainErrors.Reservation.ResourceNotFound;
                    if (resource != null && needsCheck)
                    {
                        if (!resource.Active && resourceId != before.ResourceId) return DomainErrors.Reservation.ResourceInactive;
                        resource.BookingsChangedAtUtc = DateTime.UtcNow;
                        if (await ClashAsync(organizationId, resource, reservationId, start, end, party, zone, ct) is { } clash) return Refuse(clash);
                    }
                }
                var booking = await _db.ClubReservations.FirstAsync(r => r.Id == reservationId && r.OrganizationId == organizationId, ct);
                if (booking.Version != before.Version) throw new DbUpdateConcurrencyException("The booking changed while it was read.");
                if (resource != null && resourceId != booking.ResourceId)
                {
                    booking.ResourceId = resource.Id;
                    booking.ResourceName = resource.Name;
                }
                if (person is { IsSuccess: true })
                {
                    booking.MemberId = person.Value.MemberId;
                    booking.MemberName = person.Value.Name;
                    booking.MemberEmail = person.Value.Email;
                }
                booking.StartAtUtc = start;
                booking.EndAtUtc = end;
                booking.PartySize = party;
                if (request.Notes != null) booking.Notes = notes;

                // What a status change does with the money.
                var releaseDeposit = false;
                var takeBackFee = false;
                var postFee = 0m;
                if (status != booking.Status)
                {
                    if (status is ReservationStatuses.Cancelled or ReservationStatuses.CheckedIn or ReservationStatuses.Completed
                        && booking.DepositChargeId != null && booking.DepositReleasedAtUtc == null)
                        releaseDeposit = true;
                    if (status == ReservationStatuses.CheckedIn && booking.Status == ReservationStatuses.NoShow
                        && booking.NoShowChargeId != null && booking.NoShowFeeReversedAtUtc == null)
                        takeBackFee = true;
                    if (status == ReservationStatuses.NoShow && booking.MemberId != null && booking.NoShowChargeId == null && resource is { NoShowFee: > 0 })
                        postFee = resource.NoShowFee;
                    if (status == ReservationStatuses.Cancelled)
                    {
                        booking.CancelledAtUtc = DateTime.UtcNow;
                        booking.CancelledByName = Who();
                    }
                    booking.Status = status;
                }
                booking.UpdatedAtUtc = DateTime.UtcNow;
                await _reads.ReadAsync("reservations", ct);
                await _db.SaveChangesAsync(ct);

                if (releaseDeposit)
                {
                    var why = status == ReservationStatuses.Cancelled ? "Booking cancelled: the deposit is given back" : "Booking kept: the deposit is given back";
                    if (await TakeBackAsync(organizationId, booking.DepositChargeId!.Value, why, ct) is { } failed) return Refuse(failed);
                    booking.DepositReleasedAtUtc = DateTime.UtcNow;
                }
                if (takeBackFee)
                {
                    if (await TakeBackAsync(organizationId, booking.NoShowChargeId!.Value, "Came after being marked a no-show", ct) is { } failed) return Refuse(failed);
                    booking.NoShowFeeReversedAtUtc = DateTime.UtcNow;
                }
                if (postFee > 0)
                {
                    var posted = await _ledger.PostChargeAsync(organizationId, new PostChargeRequest
                    {
                        MemberId = booking.MemberId,
                        Kind = "Booking",
                        Description = Clip($"No-show: {booking.ResourceName}, {Span(booking.StartAtUtc, booking.EndAtUtc, zone)}", 500),
                        Amount = postFee,
                    }, $"noshow:{booking.Id}", ct);
                    if (!posted.IsSuccess) return Refuse(posted.Error);
                    booking.NoShowFee = postFee;
                    booking.NoShowChargeId = posted.Value.Id;
                }
                await _db.SaveChangesAsync(ct);
                if (transaction != null) await transaction.CommitAsync(ct);
                var paid = await PaidAsync(booking.DepositChargeId is Guid c ? [c] : [], ct);
                return ToDto(booking, paid);
            }
            catch (Exception ex) when (ClubEventService.LostRace(ex))
            {
                _db.ChangeTracker.Clear();
                if (attempt >= Attempts) return DomainErrors.Reservation.Changed;
            }
            finally
            {
                if (transaction != null) await transaction.DisposeAsync();
            }
        }
    }

    public async Task<Result> DeleteAsync(Guid? organizationId, Guid reservationId, CancellationToken ct = default)
    {
        var booking = await _db.ClubReservations.FirstOrDefaultAsync(r => r.Id == reservationId && r.OrganizationId == organizationId, ct);
        if (booking == null) return DomainErrors.Reservation.NotFound;
        if (booking.PrivateEventId != null) return DomainErrors.PrivateEvent.HoldIsTheEvents;
        // A deposit or a fee on the member's account names this booking: it stays, cancelled.
        if (booking.DepositChargeId != null || booking.NoShowChargeId != null) return DomainErrors.Reservation.HasMoney;
        _db.ClubReservations.Remove(booking);
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            Forget();
            return DomainErrors.Reservation.Changed;
        }
        return Result.Success();
    }

    // ── private events ───────────────────────────────────────────────────────

    /// <remarks>
    /// Each resource's row is taken first, as for any booking, so a member booking the room at the
    /// same moment is decided one after the other with the hold. A hold takes the resource's whole
    /// capacity: a private party has the room to itself, whether the room is booked by the table or
    /// by the head.
    /// </remarks>
    public async Task<Result<IReadOnlyList<ReservationDto>>> HoldForPrivateEventAsync(Guid? organizationId, Guid privateEventId, string label,
        IReadOnlyList<Guid> resourceIds, DateTime startUtc, DateTime endUtc, string status, CancellationToken ct = default)
    {
        if (Times(startUtc, endUtc) == null) return DomainErrors.Reservation.TimesInvalid;
        if (status is not (ReservationStatuses.Pending or ReservationStatuses.Confirmed)) return DomainErrors.Reservation.StatusInvalid;
        var wanted = resourceIds.Distinct().ToList();
        var zone = await ZoneAsync(organizationId, ct);
        var name = Clip(label, MaxName);

        for (var attempt = 1; ; attempt++)
        {
            var transaction = await BeginAsync(ct);
            try
            {
                var holds = await _db.ClubReservations
                    .Where(r => r.OrganizationId == organizationId && r.PrivateEventId == privateEventId && ReservationStatuses.Holding.Contains(r.Status))
                    .ToListAsync(ct);
                var resources = await _db.ClubResources
                    .Where(r => r.OrganizationId == organizationId && (wanted.Contains(r.Id) || holds.Select(h => h.ResourceId).Contains(r.Id)))
                    .ToListAsync(ct);
                foreach (var resourceId in wanted)
                {
                    var resource = resources.FirstOrDefault(r => r.Id == resourceId);
                    if (resource == null) return Refuse(DomainErrors.Reservation.ResourceNotFound);
                    var held = holds.FirstOrDefault(h => h.ResourceId == resourceId);
                    if (!resource.Active && held == null) return Refuse(DomainErrors.Reservation.ResourceInactive);
                    // The resource's row first: a member's booking of the same slot is decided after this.
                    resource.BookingsChangedAtUtc = DateTime.UtcNow;
                    if (await ClashAsync(organizationId, resource, held?.Id, startUtc, endUtc, resource.Capacity, zone, ct) is { } clash) return Refuse(clash);
                }
                await _reads.ReadAsync("reservations", ct);
                await _db.SaveChangesAsync(ct);

                var now = DateTime.UtcNow;
                foreach (var hold in holds.Where(h => !wanted.Contains(h.ResourceId)))
                {
                    hold.Status = ReservationStatuses.Cancelled;
                    hold.CancelledAtUtc = now;
                    hold.CancelledByName = Who();
                    hold.UpdatedAtUtc = now;
                }
                foreach (var resourceId in wanted)
                {
                    var resource = resources.First(r => r.Id == resourceId);
                    var held = holds.FirstOrDefault(h => h.ResourceId == resourceId);
                    if (held == null)
                    {
                        _db.ClubReservations.Add(new ClubReservation
                        {
                            Id = Guid.NewGuid(),
                            OrganizationId = organizationId,
                            ResourceId = resource.Id,
                            ResourceName = resource.Name,
                            MemberName = name,
                            PartySize = resource.Capacity,
                            StartAtUtc = startUtc,
                            EndAtUtc = endUtc,
                            Status = status,
                            Currency = resource.Currency,
                            PrivateEventId = privateEventId,
                            CreatedAtUtc = now,
                            CreatedByUserId = _user.UserId,
                            CreatedByName = Who(),
                            UpdatedAtUtc = now,
                        });
                        continue;
                    }
                    held.StartAtUtc = startUtc;
                    held.EndAtUtc = endUtc;
                    held.PartySize = resource.Capacity;
                    held.MemberName = name;
                    held.Status = status;
                    held.UpdatedAtUtc = now;
                }
                await _db.SaveChangesAsync(ct);
                if (transaction != null) await transaction.CommitAsync(ct);
                break;
            }
            catch (Exception ex) when (ClubEventService.LostRace(ex))
            {
                _db.ChangeTracker.Clear();
                if (attempt >= Attempts) return DomainErrors.Reservation.ResourceChanged;
            }
            finally
            {
                if (transaction != null) await transaction.DisposeAsync();
            }
        }
        _db.ChangeTracker.Clear();
        var rows = await _db.ClubReservations.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId && r.PrivateEventId == privateEventId && ReservationStatuses.Holding.Contains(r.Status))
            .OrderBy(r => r.ResourceName).ToListAsync(ct);
        var paid = new Dictionary<Guid, decimal>();
        return rows.Select(r => ToDto(r, paid)).ToList();
    }

    public async Task<Result> ReleasePrivateEventAsync(Guid? organizationId, Guid privateEventId, string status, CancellationToken ct = default)
    {
        if (status is not (ReservationStatuses.Cancelled or ReservationStatuses.Completed)) return DomainErrors.Reservation.StatusInvalid;
        var holds = await _db.ClubReservations
            .Where(r => r.OrganizationId == organizationId && r.PrivateEventId == privateEventId && ReservationStatuses.Holding.Contains(r.Status))
            .ToListAsync(ct);
        if (holds.Count == 0) return Result.Success();
        var now = DateTime.UtcNow;
        foreach (var hold in holds)
        {
            hold.Status = status;
            hold.UpdatedAtUtc = now;
            if (status == ReservationStatuses.Cancelled)
            {
                hold.CancelledAtUtc = now;
                hold.CancelledByName = Who();
            }
        }
        try
        {
            await _db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            Forget();
            return DomainErrors.Reservation.Changed;
        }
        return Result.Success();
    }

    // ── rules ────────────────────────────────────────────────────────────────

    /// <summary>Where a booking can go from where it is.</summary>
    private static bool CanMove(string from, string to) => (from, to) switch
    {
        (ReservationStatuses.Pending, _) => to is ReservationStatuses.Confirmed or ReservationStatuses.CheckedIn or ReservationStatuses.Completed or ReservationStatuses.Cancelled or ReservationStatuses.NoShow,
        (ReservationStatuses.Confirmed, _) => to is ReservationStatuses.Pending or ReservationStatuses.CheckedIn or ReservationStatuses.Completed or ReservationStatuses.Cancelled or ReservationStatuses.NoShow,
        // A check-in made in error can be undone; the deposit it gave back stays given back.
        (ReservationStatuses.CheckedIn, _) => to is ReservationStatuses.Confirmed or ReservationStatuses.Completed,
        // Marked a no-show, then came after all.
        (ReservationStatuses.NoShow, _) => to is ReservationStatuses.CheckedIn,
        _ => false,
    };

    /// <summary>
    /// Whether <paramref name="party"/> people fit in <paramref name="resource"/> from
    /// <paramref name="start"/> to <paramref name="end"/>, beside the bookings that hold it then;
    /// the refusal names what is in the way.
    /// </summary>
    private async Task<Error?> ClashAsync(Guid? organizationId, ClubResource resource, Guid? except, DateTime start, DateTime end, int party, TimeZoneInfo zone, CancellationToken ct)
    {
        var holding = await Holding(organizationId, start, end)
            .Where(r => r.ResourceId == resource.Id && (except == null || r.Id != except))
            .OrderBy(r => r.StartAtUtc).ThenBy(r => r.CreatedAtUtc)
            .ToListAsync(ct);
        return Clash(resource, holding, start, party, zone);
    }

    /// <summary>The bookings that hold any resource at some time between <paramref name="start"/> and <paramref name="end"/>.</summary>
    private IQueryable<ClubReservation> Holding(Guid? organizationId, DateTime start, DateTime end) =>
        _db.ClubReservations.AsNoTracking()
            .Where(r => r.OrganizationId == organizationId
                && (r.Status == ReservationStatuses.Pending || r.Status == ReservationStatuses.Confirmed || r.Status == ReservationStatuses.CheckedIn)
                && r.StartAtUtc < end && r.EndAtUtc > start);

    /// <summary>
    /// The rule itself, for a time from <paramref name="start"/> on and the bookings that hold the
    /// resource in it, soonest first. The free times are worked out by it too (FreeAsync).
    /// </summary>
    private static Error? Clash(ClubResource resource, IReadOnlyList<ClubReservation> holding, DateTime start, int party, TimeZoneInfo zone)
    {
        if (party > resource.Capacity) return DomainErrors.Reservation.TooBig(resource.Name, resource.Capacity, party);
        if (holding.Count == 0) return null;
        // A private event has the space to itself. Its hold is the room's capacity when it was
        // made, so in a shared room a capacity raised since would have let bookings in beside the
        // party; the hold is in the way whatever the numbers say.
        if (holding.FirstOrDefault(r => r.PrivateEventId != null) is { } hire)
            return DomainErrors.Reservation.Overlaps(resource.Name, Span(hire.StartAtUtc, hire.EndAtUtc, zone), hire.MemberName, StatusWords(hire.Status));
        if (resource.BookingMode != BookingModes.Shared)
        {
            var first = holding[0];
            return DomainErrors.Reservation.Overlaps(resource.Name, Span(first.StartAtUtc, first.EndAtUtc, zone), first.MemberName, StatusWords(first.Status));
        }
        // Shared: how many are there at the busiest moment of the time asked. That moment is
        // one where a booking begins (or the time asked begins), so only those are counted.
        var moments = holding.Select(r => r.StartAtUtc < start ? start : r.StartAtUtc).Append(start).Distinct();
        var busiest = moments
            .Select(at => (At: at, There: holding.Where(r => r.StartAtUtc <= at && r.EndAtUtc > at).ToList()))
            .OrderByDescending(m => m.There.Sum(r => r.PartySize)).ThenBy(m => m.At)
            .First();
        var booked = busiest.There.Sum(r => r.PartySize);
        return booked + party <= resource.Capacity ? null
            : DomainErrors.Reservation.Full(resource.Name, resource.Capacity, booked, At(busiest.At, zone), busiest.There.Count, party);
    }

    /// <summary>A booking is for a member, whose name and email come from their record, or for a guest by name.</summary>
    private sealed record Person(Guid? MemberId, string Name, string? Email);

    private async Task<Result<Person>> PersonAsync(Guid? organizationId, Guid? memberId, string? guestName, string? guestEmail, CancellationToken ct)
    {
        if (memberId is Guid id)
        {
            var member = await _db.ClubMembers.AsNoTracking().FirstOrDefaultAsync(m => m.Id == id && m.OrganizationId == organizationId, ct);
            if (member == null) return DomainErrors.Reservation.MemberNotFound;
            var email = string.IsNullOrWhiteSpace(member.Email) ? null : Clip(member.Email.Trim(), MaxEmail);
            return new Person(member.Id, Clip($"{member.FirstName} {member.LastName}".Trim(), MaxName), email);
        }
        var name = (guestName ?? "").Trim();
        if (name.Length == 0) return DomainErrors.Reservation.NameRequired;
        if (name.Length > MaxName) return DomainErrors.Reservation.TooLong("A name", MaxName);
        var address = (guestEmail ?? "").Trim();
        if (address.Length > MaxEmail) return DomainErrors.Reservation.TooLong("An email", MaxEmail);
        return new Person(null, name, address.Length == 0 ? null : address);
    }

    /// <summary>
    /// Takes a deposit or a fee back by the ledger's rules: a void entry, and anything already
    /// paid for it house credit again. One a manager voided already needs nothing more.
    /// </summary>
    private async Task<Error?> TakeBackAsync(Guid? organizationId, Guid chargeId, string reason, CancellationToken ct)
    {
        var cancelled = await _ledger.CancelChargeAsync(organizationId, chargeId, reason, ct);
        if (cancelled.IsSuccess || cancelled.Error == DomainErrors.Club.ChargeVoided || cancelled.Error == DomainErrors.Club.ChargeNotFound) return null;
        return cancelled.Error;
    }

    // ── answers ──────────────────────────────────────────────────────────────

    private static ClubResourceDto ToDto(ClubResource r) => new()
    {
        Id = r.Id,
        Name = r.Name,
        Kind = r.Kind,
        Capacity = r.Capacity,
        Description = r.Description,
        BookingMode = r.BookingMode,
        DepositAmount = r.DepositAmount,
        NoShowFee = r.NoShowFee,
        Currency = r.Currency,
        Active = r.Active,
        MemberBooking = r.MemberBooking,
        SortOrder = r.SortOrder,
        Version = r.EditVersion,
    };

    private static ReservationDto ToDto(ClubReservation r, IReadOnlyDictionary<Guid, decimal> paid)
    {
        var depositState = r.DepositWaived ? "waived"
            : r.DepositChargeId is not Guid charge ? "none"
            : r.DepositReleasedAtUtc != null ? "released"
            : r.Status == ReservationStatuses.NoShow ? "kept"
            : paid.GetValueOrDefault(charge) >= r.DepositAmount ? "paid"
            : "charged";
        return new ReservationDto
        {
            Id = r.Id,
            ResourceId = r.ResourceId,
            ResourceName = r.ResourceName,
            MemberId = r.MemberId,
            MemberName = r.MemberName,
            MemberEmail = r.MemberEmail,
            PartySize = r.PartySize,
            StartAtUtc = r.StartAtUtc,
            EndAtUtc = r.EndAtUtc,
            Status = r.Status,
            Notes = r.Notes,
            Currency = r.Currency,
            DepositAmount = r.DepositAmount,
            DepositState = depositState,
            DepositChargeId = r.DepositChargeId,
            DepositWaivedReason = r.DepositWaivedReason,
            NoShowFee = r.NoShowFee,
            NoShowChargeId = r.NoShowChargeId,
            NoShowFeeState = r.NoShowChargeId == null ? null : r.NoShowFeeReversedAtUtc != null ? "reversed" : "charged",
            PrivateEventId = r.PrivateEventId,
            CreatedByName = r.CreatedByName,
            CreatedAtUtc = r.CreatedAtUtc,
            CancelledAtUtc = r.CancelledAtUtc,
            CancelledByName = r.CancelledByName,
            UpdatedAtUtc = r.UpdatedAtUtc,
            Version = r.Version,
        };
    }

    /// <summary>What each of these charges has been paid, net of what was taken back.</summary>
    private async Task<IReadOnlyDictionary<Guid, decimal>> PaidAsync(IReadOnlyCollection<Guid> chargeIds, CancellationToken ct) =>
        chargeIds.Count == 0 ? new Dictionary<Guid, decimal>()
        : await _db.ClubPaymentAllocations.AsNoTracking()
            .Where(a => chargeIds.Contains(a.ChargeId))
            .GroupBy(a => a.ChargeId).Select(g => new { ChargeId = g.Key, Paid = g.Sum(a => a.Amount) })
            .ToDictionaryAsync(g => g.ChargeId, g => g.Paid, ct);

    // ── helpers ──────────────────────────────────────────────────────────────

    /// <summary>A refusal decided part-way: nothing of the change is kept.</summary>
    private Error Refuse(Error error)
    {
        Forget();
        return error;
    }

    private async Task<IDbContextTransaction?> BeginAsync(CancellationToken ct) =>
        _db.Database.IsRelational() && _db.Database.CurrentTransaction == null
            ? await _db.Database.BeginTransactionAsync(ct)
            : null;

    private void Forget()
    {
        foreach (var entry in _db.ChangeTracker.Entries()
                     .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted).ToList())
            entry.State = EntityState.Detached;
    }

    private async Task<string> CurrencyAsync(Guid? organizationId, CancellationToken ct)
    {
        if (organizationId == null) return RegionalSettings.DefaultCurrency;
        var currency = await _db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.Currency).FirstOrDefaultAsync(ct);
        return RegionalSettings.TryCurrency(currency, out var code) ? code : RegionalSettings.DefaultCurrency;
    }

    private async Task<TimeZoneInfo> ZoneAsync(Guid? organizationId, CancellationToken ct)
    {
        var zone = organizationId == null ? null
            : await _db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.TimeZone).FirstOrDefaultAsync(ct);
        return RegionalSettings.ZoneOf(zone);
    }

    private static DateTime Local(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), zone);

    /// <summary>"on Sat 14 Nov from 14:00 to 15:00", or with both days when it runs past midnight.</summary>
    private static string Span(DateTime startUtc, DateTime endUtc, TimeZoneInfo zone)
    {
        var start = Local(startUtc, zone);
        var end = Local(endUtc, zone);
        return start.Date == end.Date
            ? $"on {start.ToString("ddd d MMM", Words)} from {start.ToString("HH:mm", Words)} to {end.ToString("HH:mm", Words)}"
            : $"from {start.ToString("ddd d MMM HH:mm", Words)} to {end.ToString("ddd d MMM HH:mm", Words)}";
    }

    private static string At(DateTime utc, TimeZoneInfo zone) => Local(utc, zone).ToString("ddd d MMM, HH:mm", Words);

    private static string StatusWords(string status) => status switch
    {
        ReservationStatuses.CheckedIn => "checked in",
        _ => status.ToLowerInvariant(),
    };

    private string? Who() => string.IsNullOrWhiteSpace(_user.UserName) ? null : Clip(_user.UserName.Trim(), 200);

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    private static Error? Notes(string? raw, out string? notes)
    {
        var text = (raw ?? "").Trim();
        notes = text.Length == 0 ? null : text;
        return text.Length > 2000 ? DomainErrors.Reservation.TooLong("Notes", 2000) : null;
    }

    /// <summary>A booking's times when they make one: the end after the start, at most 14 days later.</summary>
    private static (DateTime Start, DateTime End)? Times(DateTime? start, DateTime? end) =>
        start is { } s && end is { } e && e > s && e - s <= TimeSpan.FromDays(14) ? (s, e) : null;

    private static decimal? Amount(decimal? value)
    {
        if (value is not { } v || v < 0 || v >= MaxAmount) return null;
        return Math.Round(v, 2, MidpointRounding.AwayFromZero);
    }

    private static DateTime? ReadDate(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return null;
        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var read)
            ? DateTime.SpecifyKind(read, DateTimeKind.Utc)
            : null;
    }
}
