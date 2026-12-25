using Assistant.Search;

namespace ACI.Application.Common;

/// <summary>
/// The words that narrow a list, compared as the search compares them. In a list with numbers and sums each of them has to
/// be there as it is written, "Mueller" being "Müller" too. What only comes near is not in it, and <see cref="Left"/> says
/// so: nobody should take the list for all there is.
/// </summary>
public sealed class LookWords
{
    /// <summary>From here up two words are one, and a text is a name and not what somebody wrote, as the search has it.</summary>
    private const double Same = 0.99, Title = 0.85;

    private sealed class One(string said)
    {
        private readonly Word _word = new(said);
        private readonly Dictionary<string, double> _heard = new(StringComparer.Ordinal);

        public string Said { get; } = said;
        public string Plain { get; } = MatchKeys.Fold(said);

        public (string Word, double Like) Nearest(IEnumerable<string> there) => there.Select(w => (w, Like(w))).DefaultIfEmpty(("", 0)).MaxBy(b => b.Item2);
        private double Like(string there) => _heard.TryGetValue(there, out var like) ? like : _heard[there] = Alike.Of(_word, new Word(there), name: true);
    }

    private readonly List<One> _asked;
    private readonly bool _phone;
    private readonly Dictionary<string, int> _near = new(StringComparer.Ordinal), _alone = new(StringComparer.Ordinal);

    public LookWords(string? words)
    {
        _asked = Texts.Words(words ?? "").Distinct().Select(w => new One(w)).ToList();
        _phone = Question.Phone().IsMatch(words ?? "");
    }

    public bool Any => _asked.Count > 0;

    /// <summary>Whether every word is somewhere in these texts, whatever its accents.</summary>
    public bool AreIn(params string?[] texts)
    {
        var text = MatchKeys.Fold(string.Join('\n', texts));
        var missing = _asked.Where(a => !text.Contains(a.Plain, StringComparison.Ordinal)).ToList();
        if (missing.Count == 0) return true;

        var there = Each(texts);
        var nearest = missing.ToDictionary(m => m, m => m.Nearest(there));
        if (nearest.Values.All(n => n.Like >= Same)) return true;
        if (nearest.Values.All(n => n.Like >= SearchIndex.Sure)) Count(_near, string.Join(' ', nearest.Values.Where(n => n.Like < Same).Select(n => n.Word)));
        foreach (var a in _asked) if (!nearest.TryGetValue(a, out var n) || n.Like >= Same) Count(_alone, a.Said);
        return false;
    }

    /// <summary>Whether they stand in a name of a record, its own or one of whom it belongs to, also as it sounds. What somebody wrote about it does not name it.</summary>
    public bool Name(SearchRecord record)
    {
        var there = Each(record.Fields.Where(f => f.Weight >= Title).Select(f => f.Text));
        return _phone || _asked.TrueForAll(a => a.Nearest(there).Like >= SearchIndex.Sure);
    }

    /// <summary>What there is to say about those that <see cref="AreIn"/> left out of a list, which has <paramref name="found"/>.</summary>
    public string? Left(int found) => LookText.Join(" ",
        _near.Count == 0 ? null : $"Not in this list, because they are only spelt nearly like it: {string.Join(", ", _near.OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).Take(5).Select(n => $"\"{n.Key}\" ({n.Value})"))}. If one of these can be meant, ask again with that spelling.",
        found > 0 || _asked.Count < 2 || _alone.Count == 0 ? null : $"Nothing has all of these words. Alone: {string.Join(", ", _asked.Select(a => $"\"{a.Said}\" {_alone.GetValueOrDefault(a.Said)}"))}.");

    private static void Count(Dictionary<string, int> of, string what) => of[what] = of.GetValueOrDefault(what) + 1;

    /// <summary>The words of these texts, and each with the next one, because "Bellerive" is also "Belle Rive".</summary>
    private static List<string> Each(IEnumerable<string?> texts) =>
        texts.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Texts.Words(t!)).SelectMany(words => words.Concat(words.Zip(words.Skip(1), string.Concat))).Distinct().ToList();
}
