using ACI.Application.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;

namespace ACI.Infrastructure.Services.Retention;

/// <summary>
/// What staff decided on the renewals board, for the other places that list memberships
/// renewing soon: the morning brief and the assistant's renewals tool. A membership marked
/// "not renewing" there (the lapsed stage, set by hand on its end) is no renewal coming up, and
/// a list that said it renews on its date would contradict the board.
/// </summary>
/// <remarks>
/// A membership marked renewed needs nothing here: marking it moves the member's renewal date on.
/// </remarks>
internal static class RenewalMarks
{
    /// <summary>The members whose current membership end nobody marked "not renewing" on the renewals board.</summary>
    public static IQueryable<ClubMember> NotMarkedNotRenewing(this IQueryable<ClubMember> members, AppDbContext db) =>
        members.Where(m => !db.ClubRenewals.Any(r => r.OrganizationId == m.OrganizationId && r.MemberId == m.Id
            && r.Source == RenewalSources.Membership && r.SubscriptionId == null
            && r.EndsAtUtc == m.RenewsAtUtc && r.Stage == RenewalStages.Lapsed));

    /// <summary>
    /// The day a membership renews, or that it does not: the date alone would say the opposite of what was decided.
    /// Within thirty days, and once it is past, it also says how far off that is.
    /// </summary>
    public static string Renews(DateTime endsAtUtc, bool renews, TimeZoneInfo zone)
    {
        var (day, ago) = (LookText.Day(endsAtUtc, zone), LookText.DaysSince(endsAtUtc, zone));
        var said = ago switch
        {
            < -SoonDays => day,
            < -1 => $"{day}, in {-ago} days",
            -1 => $"{day}, tomorrow",
            0 => $"{day}, today",
            1 => $"{day}, yesterday",
            _ => $"{day}, {ago} days ago",
        };
        return renews ? said : $"no, it {(ago > 0 ? "ended" : "ends")} on {said}";
    }

    /// <summary>How soon a renewal is one coming up, as for the morning brief and the recap.</summary>
    public const int SoonDays = 30;
}
