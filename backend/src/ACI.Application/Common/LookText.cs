using System.Globalization;
using System.Text.RegularExpressions;
using Assistant.Search;

namespace ACI.Application.Common;

/// <summary>How what Claude looks up is written: days, times, amounts and short texts, ready to be said.</summary>
public static partial class LookText
{
    /// <summary>As much of a text as fits in a list.</summary>
    public const int ShortText = 600;

    /// <summary>As much as is given of the text a record was opened for.</summary>
    public const int WholeText = 4000;

    /// <summary>"Famille Rochat" is looked for as Rochat, but a family membership is not any membership.</summary>
    private static readonly HashSet<string> Family = new(["family", "famille", "familie"], StringComparer.Ordinal);

    [GeneratedRegex("member|mitglied|adh[ée]sion", RegexOptions.IgnoreCase)]
    private static partial Regex Membership();

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|_")]
    private static partial Regex Joints();

    public static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);

    /// <summary>The day it was in the workspace, "2026-11-02".</summary>
    public static string Day(DateTime utc, TimeZoneInfo zone) => RegionalSettings.TodayIn(zone, utc).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>How many days ago, by the workspace's calendar: 1 since yesterday evening.</summary>
    public static int DaysSince(DateTime utc, TimeZoneInfo zone) => RegionalSettings.TodayIn(zone, DateTime.UtcNow).DayNumber - RegionalSettings.TodayIn(zone, utc).DayNumber;

    /// <summary>The time on the workspace's clock, "14:30".</summary>
    public static string Time(DateTime utc, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTimeFromUtc(Utc(utc), zone).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>"CHF 12,000" or "CHF 12.50".</summary>
    public static string? Money(decimal? amount, string? currency) =>
        amount is not decimal value ? null : $"{currency} {value.ToString(value % 1 == 0 ? "#,##0" : "#,##0.00", CultureInfo.InvariantCulture)}".Trim();

    /// <summary>A code as people say it: "signed_by_client" is "Signed by client", "CheckedIn" is "Checked in".</summary>
    public static string? Words(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        var words = Joints().Replace(code.Trim(), " ").ToLowerInvariant();
        return char.ToUpperInvariant(words[0]) + words[1..];
    }

    /// <summary>"1 guest", "3 guests".</summary>
    public static string Count(int number, string one, string many) => $"{number} {(number == 1 ? one : many)}";

    /// <summary>The parts that say something, with <paramref name="between"/> between them; null when none does.</summary>
    public static string? Join(string between, params string?[] parts)
    {
        var said = string.Join(between, parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
        return said.Length == 0 ? null : said;
    }

    /// <summary>The words of a question that tell one record from another: not "de" or "with", unless there is nothing else. A phone number is one word.</summary>
    public static IReadOnlyList<string> Telling(string words)
    {
        if (Question.Phone().IsMatch(words)) return [words];
        var all = words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => Texts.Words(w).Count > 0).ToList();
        var family = Membership().IsMatch(words);
        var telling = all.Where(w => Texts.Words(w).Any(part => !Question.IsLight(part) || (family && Family.Contains(part)))).ToList();
        return telling.Count > 0 ? telling : all;
    }

    /// <summary>Whether both mean one place: that of an event is typed by hand, "On the lake terrace" for the space "Lake terrace".</summary>
    public static bool SamePlace(string? place, string space)
    {
        var (said, named) = (Texts.Words(place ?? ""), Texts.Words(space));
        return said.Count > 0 && named.Count > 0 && (said.All(named.Contains) || named.All(said.Contains));
    }

    public static string? Clip(string? text, int max = ShortText)
    {
        var said = text?.Trim();
        if (string.IsNullOrEmpty(said)) return null;
        return said.Length <= max ? said : said[..(char.IsHighSurrogate(said[max - 2]) ? max - 2 : max - 1)] + "…";
    }
}
