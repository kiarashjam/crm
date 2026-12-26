using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantWorkReads"/>
/// <remarks>
/// The database narrows by what it can compare. The rest (a state that follows from a stage, a word
/// without its accents) is worked out here from a few columns, with one query for each table.
/// </remarks>
public sealed partial class AssistantWorkReads : IAssistantWorkReads
{
    private const int MaxGroups = 50;

    private readonly AppDbContext _db;
    private readonly IWorkspaceModules _modules;
    private readonly IWorkspaceRecords _records;
    private readonly IAssistantSearch _search;

    public AssistantWorkReads(AppDbContext db, IWorkspaceModules modules, IWorkspaceRecords records, IAssistantSearch search)
    {
        _db = db;
        _modules = modules;
        _records = records;
        _search = search;
    }

    /// <summary>The workspace's currency, its calendar, which days and months are counted on, and after how many days its deals go quiet.</summary>
    private sealed record Place(string Currency, TimeZoneInfo Zone, DateTime Now, int QuietDays)
    {
        public DateOnly DayOf(DateTime utc) => RegionalSettings.TodayIn(Zone, utc);
        public DateTime Start(DateOnly day) => RegionalSettings.StartOfDayUtc(day, Zone);

        /// <summary>By the calendar, as people count how long somebody waits: who came yesterday evening has waited one day.</summary>
        public int DaysSince(DateTime utc) => DayOf(Now).DayNumber - DayOf(utc).DayNumber;

        /// <summary>An amount without a currency is in the workspace's.</summary>
        public string CurrencyOf(string? currency) => string.IsNullOrWhiteSpace(currency) ? Currency : currency.Trim().ToUpperInvariant();
    }

    private async Task<Place> PlaceAsync(Guid organizationId, CancellationToken ct)
    {
        var org = await _db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => new { o.Currency, o.TimeZone, o.StaleDealDays }).FirstAsync(ct);
        return new Place(RegionalSettings.TryCurrency(org.Currency, out var code) ? code : RegionalSettings.DefaultCurrency, RegionalSettings.ZoneOf(org.TimeZone), DateTime.UtcNow, org.StaleDealDays);
    }

    /// <summary>Reads what somebody asked for, and keeps the first thing that cannot be asked here.</summary>
    private sealed class Asked
    {
        public Asked(AssistantWorkQuery query)
        {
            Take = Math.Clamp(query.Take ?? 20, 0, 100);
            Page = Math.Clamp(query.Page ?? 1, 1, 100_000);
            ListsRows = query.Take is > 0 || query is AssistantToDoQuery or AssistantCompanyQuery;
            if (AreFew(query.Words)) Words = LookWords.OneOf(query.Words ?? []);
        }

        /// <summary>Whether so many wordings can be looked for; refused otherwise.</summary>
        public bool AreFew(IReadOnlyList<string>? wordings)
        {
            if (wordings?.Count > LookWords.MaxWordings) Refuse(DomainErrors.AssistantDoor.Unanswerable($"Give at most {LookWords.MaxWordings} wordings."));
            else if (wordings?.Any(w => w.Length > LookWords.MaxLetters) == true) Refuse(DomainErrors.AssistantDoor.Unanswerable($"Use at most {LookWords.MaxLetters} letters for the words."));
            else return true;
            return false;
        }

        public Error? Refusal { get; private set; }

        /// <summary>What there is to say about what a filter left.</summary>
        public string? Note { get; private set; }

        public void Say(string? note) => Note = LookText.Join(" ", Note, note);

        public int Take { get; }
        public int Page { get; }

        /// <summary>Whether a question for groups wants the list too. Then the page is the list's, and else the groups'.</summary>
        public bool ListsRows { get; }

        public LookWords Words { get; } = new(null);

        public void Refuse(Error why) => Refusal ??= why;

        /// <summary>A period or a range the wrong way round holds nothing, which would read as "there are none".</summary>
        public void InOrder<T>(string from, T? first, string to, T? last) where T : struct, IComparable<T>
        {
            if (first is T start && last is T end && end.CompareTo(start) < 0) Refuse(DomainErrors.AssistantDoor.Unanswerable($"\"{from}\" and \"{to}\" are the wrong way round."));
        }

        /// <summary>Which of <paramref name="there"/> goes by this id or name, whatever its capitals and accents; null when nothing was asked.</summary>
        public IReadOnlyList<T>? Pick<T>(string what, string? asked, IReadOnlyCollection<T> there, Func<T, string> name, Func<T, Guid?>? id = null)
        {
            if (string.IsNullOrWhiteSpace(asked)) return null;
            var wanted = MatchKeys.Fold(asked);
            var byId = Guid.TryParse(asked, out var given);
            var found = there.Where(t => MatchKeys.Fold(name(t)) == wanted || (byId && id?.Invoke(t) == given)).ToList();
            // What sounds like it first, so that a long list of names still helps.
            if (found.Count == 0)
                Refuse(DomainErrors.AssistantDoor.UnknownChoice(what, asked.Trim(),
                    there.Select(name).Distinct().OrderByDescending(n => MatchKeys.Fold(n).Contains(wanted)).ToList()));
            return found;
        }

        /// <summary>The same for several at once, folded, to compare with.</summary>
        public IReadOnlySet<string>? PickAll(string what, IReadOnlyList<string>? asked, IReadOnlyCollection<string> there)
        {
            if (asked is not { Count: > 0 }) return null;
            if (asked.Count > 20) Refuse(DomainErrors.AssistantDoor.Unanswerable($"Ask for at most 20 at once ({what})."));
            return asked.SelectMany(one => Pick(what, one, there, t => t) ?? []).Select(MatchKeys.Fold).ToHashSet();
        }

        /// <summary>
        /// Of what people typed by hand, folded: just this, else all that hold it. A word that is nowhere is refused, and so
        /// <paramref name="there"/> is all there is, whatever the other filters leave; when nobody typed anything there is no word to know.
        /// </summary>
        /// <param name="without">How those without any are called.</param>
        /// <param name="nobody">What to say when all are without.</param>
        public IReadOnlySet<string>? PickTyped(string what, string? asked, IReadOnlyCollection<string> there, string without, string nobody)
        {
            var wanted = MatchKeys.Fold(asked);
            if (wanted.Length == 0) return null;
            if (wanted != MatchKeys.Fold(without) && there.All(t => t == without))
            {
                Say(nobody);
                return new HashSet<string>();
            }
            var holding = Holding(wanted, there);
            if (holding.Count == 0) Pick(what, asked, there, t => t);
            return holding;
        }

        /// <summary>
        /// The same for a town, folded, in whichever language somebody wrote it. That nobody is from there is an answer and
        /// no mistake, so it is said and not refused.
        /// </summary>
        public IReadOnlySet<string>? PickTown(string? asked, IEnumerable<string?> there, string whose)
        {
            if (Blank(asked) is not { } town) return null;
            var towns = there.OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
            var same = towns.Where(t => LookWords.IsSameTown(town, t)).ToList();
            var holding = towns.Append(NoTown).Except(same).Where(t => MatchKeys.Fold(t).Contains(MatchKeys.Fold(town))).ToList();
            if (same.Count + holding.Count == 0) Say($"No {whose} is written down in \"{town}\". Towns that are: {LookText.Join(", ", [.. towns.Take(20)]) ?? "none"}.");
            // "1003 Lausanne" is the same place and "Le Mont-sur-Lausanne" is not.
            if (same.Count > 0 && holding.Count > 0) Say($"Not in this list, because it may be another place: {string.Join(", ", holding.Take(10).Select(t => $"\"{t}\""))}.");
            return (same.Count > 0 ? same : holding).Select(MatchKeys.Fold).ToHashSet();
        }

        /// <summary>What was typed just so, else all that hold it.</summary>
        private static HashSet<string> Holding(string wanted, IEnumerable<string> there)
        {
            var holding = there.Select(MatchKeys.Fold).Where(t => t.Contains(wanted)).ToHashSet();
            return holding.Contains(wanted) ? new HashSet<string> { wanted } : holding;
        }

        public string? Word(string what, string? asked, params string[] words) => Pick(what, asked, words, w => w)?.FirstOrDefault();

        public IReadOnlyList<Guid>? Ids(IReadOnlyList<Guid>? ids)
        {
            if (ids?.Count > 100) Refuse(DomainErrors.AssistantDoor.Unanswerable("Ask for at most 100 ids at once."));
            return ids;
        }
    }

    /// <summary>A colleague by id, for a filter: somebody of this team.</summary>
    private async Task<Guid?> ColleagueAsync(Asked asked, string? who, Guid organizationId, CancellationToken ct)
    {
        if (Guid.TryParse(who, out var id) && await _db.OrganizationMembers.AnyAsync(m => m.OrganizationId == organizationId && m.UserId == id, ct)) return id;
        asked.Refuse(DomainErrors.AssistantDoor.UnknownChoice("colleague", who ?? "", []));
        return null;
    }

    /// <summary>
    /// How many there are of each, by the spelling most of them have, the most first; months in their own order, the newest
    /// on the first page. More: how many come after this page.
    /// </summary>
    /// <param name="tell">What else there is to say about a group, from its rows.</param>
    /// <param name="worth">Its sum in each currency, the main one first: then the biggest groups come first, and not those with the most in them.</param>
    /// <param name="inOrder">The place of a group that has one of its own, such as a stage: then they come in that order.</param>
    private static (IReadOnlyList<AssistantWorkGroup> Groups, int? More) Grouped<T>(
        Asked asked, IEnumerable<T> rows, Func<T, (Guid? Id, string Key)> by, bool months = false, Func<AssistantWorkGroup, List<T>, AssistantWorkGroup>? tell = null, Func<List<T>, decimal[]>? worth = null, Func<Guid?, string, int>? inOrder = null)
    {
        var groups = rows.GroupBy(r => (by(r).Id, Key: MatchKeys.Fold(by(r).Key)))
            .Select(g => (Group: new AssistantWorkGroup(
                g.GroupBy(r => by(r).Key).OrderByDescending(s => s.Count()).ThenBy(s => s.Key, StringComparer.Ordinal).First().Key, g.Count(), Id: g.Key.Id), Rows: g.ToList()))
            .OrderBy(g => inOrder?.Invoke(g.Group.Id, g.Group.Key) ?? 0)
            .ThenByDescending(g => worth?.Invoke(g.Rows) ?? [], Comparer<decimal[]>.Create((a, b) => a.Zip(b, decimal.Compare).FirstOrDefault(c => c != 0)))
            .ThenByDescending(g => months ? 0 : g.Group.Count).ThenBy(g => g.Group.Key, StringComparer.Ordinal)
            .ToList();
        var before = asked.ListsRows ? 0 : (asked.Page - 1) * MaxGroups;
        var shown = months ? groups.SkipLast(before).TakeLast(MaxGroups) : groups.Skip(before).Take(MaxGroups);
        return (shown.Select(g => tell == null ? g.Group : tell(g.Group, g.Rows)).ToList(), groups.Count - before > MaxGroups ? groups.Count - before - MaxGroups : null);
    }

    /// <summary>What is the same in all of them, by the field of a row; null of one alone, or when they have nothing in common.</summary>
    private static IReadOnlyDictionary<string, string>? AllHave<T>(IReadOnlyCollection<T> found, params (string Field, Func<T, string?> Of)[] fields)
    {
        if (found.Count < 2) return null;
        var same = fields.Select(f => (f.Field, Values: found.Select(f.Of).Distinct().Take(2).ToList())).Where(f => f.Values is [not null]).ToDictionary(f => f.Field, f => f.Values[0]!);
        return same.Count == 0 ? null : same;
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static string MonthOf(DateOnly? day) => day is DateOnly d ? $"{d:yyyy-MM}" : "No day";

    internal static IReadOnlyDictionary<string, decimal> Sum(IEnumerable<(string Currency, decimal? Amount)> money) =>
        money.Where(m => m.Amount != null)
            .GroupBy(m => m.Currency, (currency, all) => (Currency: currency, Total: Math.Round(all.Sum(m => m.Amount!.Value), 2)))
            .OrderByDescending(s => s.Total).ThenBy(s => s.Currency, StringComparer.Ordinal)
            .ToDictionary(s => s.Currency, s => s.Total);
}
