using System.Globalization;
using System.Text;

namespace ACI.Application.Common;

/// <summary>
/// How the look-ups for Claude read what they are asked: a choice, a period, a page. What cannot be read
/// is refused: a filter that is quietly left out gives an answer that looks right and is wrong.
/// </summary>
public static class LookInput
{
    /// <summary>Of an answer's groups this many are given, and how many more there are.</summary>
    public const int MostGroups = 50;

    /// <summary>The one of <paramref name="known"/> that was meant, whatever its capitals, accents, spaces and hyphens.</summary>
    public static Error? Choice(string what, string? asked, IReadOnlyCollection<string> known, out string? choice)
    {
        choice = asked == null ? null : known.FirstOrDefault(k => Same(k, asked));
        return asked == null || choice != null ? null : DomainErrors.AssistantLook.UnknownChoice(what, asked, known.Select(Plain));
    }

    public static bool Same(string a, string b) => Letters(a) == Letters(b);

    private static string Letters(string text) =>
        string.Concat(text.Normalize(NormalizationForm.FormD).Where(char.IsLetterOrDigit)).ToLowerInvariant();

    /// <summary>A word of the code as people read it: "CheckedIn" is "Checked in", "at_risk" is "At risk".</summary>
    public static string Plain(string word)
    {
        var plain = new StringBuilder();
        foreach (var c in word.Replace('_', ' '))
        {
            if (plain.Length == 0) plain.Append(char.ToUpperInvariant(c));
            else if (char.IsUpper(c) && plain[^1] != ' ') plain.Append(' ').Append(char.ToLowerInvariant(c));
            else plain.Append(c);
        }
        return plain.ToString();
    }

    /// <summary>
    /// A period between two days of the workspace, both included ("2026-12-27"), or two moments
    /// ("2026-12-27T18:00:00Z"). Without an end it has none.
    /// </summary>
    /// <param name="otherwise">Where it starts when nobody says: today, when this is left out.</param>
    public static Error? Period(string? from, string? to, TimeZoneInfo zone, out DateTime fromUtc, out DateTime? toUtc, DateTime? otherwise = null)
    {
        toUtc = null;
        fromUtc = otherwise ?? RegionalSettings.StartOfDayUtc(RegionalSettings.TodayIn(zone, DateTime.UtcNow), zone);
        if (from != null && Moment("from", from, zone, out fromUtc) is { } wrong) return wrong;
        if (to != null)
        {
            // The last day counts whole: the period ends where the next day starts.
            if (Moment("to", to, zone, out var end, daysOn: 1) is { } wrongEnd) return wrongEnd;
            toUtc = end;
        }
        return fromUtc >= toUtc ? DomainErrors.AssistantLook.Invalid($"The period ends before it starts, which is on {RegionalSettings.TodayIn(zone, fromUtc):yyyy-MM-dd}.") : null;
    }

    /// <summary>A day's first moment in the workspace, or the moment itself.</summary>
    /// <param name="daysOn">For a day: the first moment of that many days later.</param>
    public static Error? Moment(string name, string text, TimeZoneInfo zone, out DateTime utc, int daysOn = 0)
    {
        utc = default;
        // Neither is taken at the ends of the calendar, where the next day or another zone is out of reach.
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day.Year is > 1900 and < 2200)
            utc = RegionalSettings.StartOfDayUtc(day.AddDays(daysOn), zone);
        // Without a zone it could be the workspace's time or UTC, which are an hour or two apart.
        else if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) && at.Kind != DateTimeKind.Unspecified && at.Year is > 1900 and < 2200)
            utc = at.ToUniversalTime();
        else
            return DomainErrors.AssistantLook.Invalid($"\"{name}\" is a day, as 2026-12-27, or a moment with its zone, as 2026-12-27T18:00:00Z.");
        return null;
    }

    /// <summary>How many to pass over and how many to give: 20 a page when nothing is asked, 100 at most.</summary>
    public static (int Skip, int Take, int Page) Paging(int? take, int? page)
    {
        var (size, number) = (Math.Clamp(take ?? 20, 1, 100), Math.Clamp(page ?? 1, 1, 1_000_000));
        return ((number - 1) * size, size, number);
    }
}
