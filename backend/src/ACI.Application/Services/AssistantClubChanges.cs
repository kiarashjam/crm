using System.Globalization;
using ACI.Application.Common;
using ACI.Domain.Entities;

namespace ACI.Application.Services;

/// <summary>
/// Where a session of Claude's may do less at the club than the person it works for. It books a space, signs
/// somebody up, takes both back, and marks how a renewal stands. Who came, what a member is let off or paid at
/// the desk, and a membership that is renewed or ends stay in the app.
/// </summary>
public static class AssistantClubChanges
{
    /// <summary>Null when Claude may ask this. What it may not is refused, never quietly left out.</summary>
    public static Error? NotForClaude(this ReservationWriteRequest booking, bool isNew)
    {
        if (!Is(booking.Status, "", ReservationStatuses.Pending, ReservationStatuses.Confirmed, ReservationStatuses.Cancelled))
            return InTheApp("Who came to a booking, and who did not, is marked in the app.");
        if (!Is(booking.Deposit, "", "charge")) return InTheApp("A deposit is recorded as paid, or waived, in the app.");
        // The app takes one, to write down what was. A year that was misheard would be one too.
        if (DateTimeOffset.TryParse(booking.EndAtUtc, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var end) && end < DateTimeOffset.UtcNow)
            return InTheApp("A booking for a time that is over is written down in the app.");
        if (isNew) return null;
        // A deposit stays on the account it was charged to, whoever has the booking.
        if (booking is not { MemberId: null, MemberName: null, MemberEmail: null, Guest: null }) return InTheApp("Who a booking is for is changed in the app.");
        // Claude is never shown the notes, so it would write over what it has not seen.
        return booking.Notes == null ? null : InTheApp("The notes on a booking are changed in the app.");
    }

    /// <summary>For signing somebody up: the app does it for these too.</summary>
    public static Error? NotForClaude(this ClubEventDto ev) =>
        ev.Status != ClubEventStatuses.Draft && ev.EndAtUtc > DateTime.UtcNow ? null : InTheApp("Somebody is put on the list of a draft, or of an event that is over, in the app.");

    public static Error? NotForClaude(this RegistrationStatusRequest place) =>
        Is(place.Status, RegistrationStatuses.Cancelled) ? null : InTheApp("Claude can only sign somebody off. Who came, and who gets a seat from the waiting list, is marked in the app.");

    public static Error? NotForClaude(this RenewalStageRequest renewal)
    {
        if (!Is(renewal.Stage, RenewalStages.Contacted, RenewalStages.AtRisk)) return InTheApp("Claude can only mark a renewal as contacted or at risk.");
        return renewal.Note == null ? null : InTheApp("The note on a renewal is changed in the app.");
    }

    private static bool Is(string? asked, params string[] allowed) => allowed.Contains((asked ?? "").Trim(), StringComparer.OrdinalIgnoreCase);

    private static Error InTheApp(string why) => new(DomainErrors.AssistantDoor.NotForAssistant.Code, why);
}
