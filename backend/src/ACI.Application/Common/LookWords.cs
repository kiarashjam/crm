using System.Text.Json;
using System.Text.Json.Serialization;
using Assistant.Search;

namespace ACI.Application.Common;

/// <summary>
/// The words that narrow a list, compared as the search compares them. In a list with numbers and sums each of them has to
/// be there as it is written, "Mueller" being "Müller" too. What only comes near is not in it, and <see cref="Left"/> says
/// so: nobody should take the list for all there is.
/// </summary>
/// <remarks>What is called differently in each language is asked in several wordings, of which one is enough: "company membership", "Firmenmitgliedschaft".</remarks>
public sealed class LookWords
{
    /// <summary>How many wordings one question may have, and how long each may be.</summary>
    public const int MaxWordings = 6, MaxLetters = 100;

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

    private sealed class Wording(string words)
    {
        public List<One> Asked { get; } = Texts.Words(words).Distinct().Select(w => new One(w)).ToList();
        public bool Phone { get; } = Question.Phone().IsMatch(words);
        public Dictionary<string, int> Alone { get; } = new(StringComparer.Ordinal);
    }

    private readonly List<Wording> _wordings;
    private readonly Dictionary<string, int> _near = new(StringComparer.Ordinal);

    public LookWords(string? words) : this(new List<string> { words ?? "" }) { }

    private LookWords(List<string> wordings) => _wordings = wordings.Select(w => new Wording(w)).Where(w => w.Asked.Count > 0).ToList();

    public static LookWords OneOf(IEnumerable<string> wordings) => new(wordings.ToList());

    public bool Any => _wordings.Count > 0;

    /// <summary>Whether every word of one of the wordings is somewhere in these texts, whatever its accents.</summary>
    public bool AreIn(params string?[] texts)
    {
        if (_wordings.Count == 0) return true;
        var text = MatchKeys.Fold(string.Join('\n', texts));
        if (_wordings.Exists(w => w.Asked.TrueForAll(a => text.Contains(a.Plain, StringComparison.Ordinal)))) return true;

        var there = Each(texts);
        var near = new List<string>();
        foreach (var wording in _wordings)
        {
            var nearest = wording.Asked.Where(a => !text.Contains(a.Plain, StringComparison.Ordinal)).ToDictionary(m => m, m => m.Nearest(there));
            if (nearest.Values.All(n => n.Like >= Same)) return true;
            if (nearest.Values.All(n => n.Like >= SearchIndex.Sure)) near.Add(string.Join(' ', nearest.Values.Where(n => n.Like < Same).Select(n => n.Word)));
            foreach (var a in wording.Asked) if (!nearest.TryGetValue(a, out var n) || n.Like >= Same) Count(wording.Alone, a.Said);
        }
        foreach (var word in near.Distinct()) Count(_near, word);
        return false;
    }

    /// <summary>Whether they stand in a name of a record, its own or one of whom it belongs to, also as it sounds. What somebody wrote about it does not name it.</summary>
    public bool Name(SearchRecord record)
    {
        var there = Each(record.Fields.Where(f => f.Weight >= Title).Select(f => f.Text));
        return _wordings.Count == 0 || _wordings.Exists(w => w.Phone || w.Asked.TrueForAll(a => a.Nearest(there).Like >= SearchIndex.Sure));
    }

    /// <summary>What there is to say about those that <see cref="AreIn"/> left out of a list, which has <paramref name="found"/>.</summary>
    public string? Left(int found)
    {
        var alone = _wordings.Where(w => found == 0 && w.Asked.Count > 1 && w.Alone.Count > 0).Select(w => string.Join(", ", w.Asked.Select(a => $"\"{a.Said}\" {w.Alone.GetValueOrDefault(a.Said)}"))).ToList();
        return LookText.Join(" ",
        [
            _near.Count == 0 ? null : $"Not in this list, because they are only spelt nearly like it: {string.Join(", ", _near.OrderByDescending(n => n.Value).ThenBy(n => n.Key, StringComparer.Ordinal).Take(5).Select(n => $"\"{n.Key}\" ({n.Value})"))}. If one of these can be meant, ask again with that spelling.",
            alone.Count == 0 ? null : $"Nothing has all {(_wordings.Count > 1 ? "the words of one wording" : "of these words")}. Alone: {string.Join("; ", alone)}.",
        ]);
    }

    /// <summary>The words of a text as they are compared: "Müller" is "Mueller" and "Zoë" is "ZOE".</summary>
    public static string[] Compared(string? text) => Texts.Words(text ?? "").Select(w => new Word(w).Fold).ToArray();

    private static void Count(Dictionary<string, int> of, string what) => of[what] = of.GetValueOrDefault(what) + 1;

    /// <summary>The words of these texts, and each with the next one, because "Bellerive" is also "Belle Rive".</summary>
    private static List<string> Each(IEnumerable<string?> texts) =>
        texts.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Texts.Words(t!)).SelectMany(words => words.Concat(words.Zip(words.Skip(1), string.Concat))).Distinct().ToList();
}

/// <summary>Reads "words" as one text, or as a list of wordings.</summary>
public sealed class WordingsConverter : JsonConverter<IReadOnlyList<string>>
{
    public override IReadOnlyList<string> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.TokenType == JsonTokenType.String
        ? [reader.GetString()!]
        : (JsonSerializer.Deserialize<string?[]>(ref reader, options) ?? []).OfType<string>().ToList();

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string> value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value.ToArray(), options);
}
