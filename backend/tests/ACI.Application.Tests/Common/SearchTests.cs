using System.Text.Json;
using Assistant.Search;
using Xunit;

/// <summary>The examples in cases.json, the same in our other systems: what the search must find, how sure it is, and what it shows.</summary>
public class SearchTests
{
    private static readonly JsonElement Examples = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "cases.json"))).RootElement;
    private static readonly SearchIndex Index = new(Examples.GetProperty("records").EnumerateArray().Select(Record).ToList());

    public static TheoryData<string> Cases => [.. Examples.GetProperty("cases").EnumerateArray().Select(c => c.GetProperty("say").GetString()!)];

    [Theory, MemberData(nameof(Cases))]
    public void Finds(string say)
    {
        var example = Examples.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("say").GetString() == say);
        var hide = Texts(example, "hide") ?? [];
        var kinds = Texts(example, "kinds");

        var answer = Index.Find(Texts(example, "words")!, visible: r => (kinds is null || kinds.Contains(r.Kind)) && !hide.Contains(r.Under));

        Assert.Equal(example.GetProperty("find").EnumerateArray().Select(h => h.ToString()), answer.Found.Select(h => JsonSerializer.Serialize(new object?[] { h.Id, h.Fit, h.Score, h.Matched, h.Quote }, Plain)));
        Assert.Equal(Numbers(example.GetProperty("counts")), answer.Counts.OrderBy(c => c.Key, StringComparer.Ordinal));
        Assert.Equal(example.TryGetProperty("alone", out var alone) ? Numbers(alone) : null, answer.Words?.OrderBy(c => c.Key, StringComparer.Ordinal));
    }

    [Fact]
    public void A_list_gets_everything_that_surely_fits()
    {
        Assert.Equal(["l3", "l4"], Index.Fitting(["Meyer"], r => r.Kind == "lead").Order());
        Assert.Empty(Index.Fitting(["Xaver Jaquet"]));
    }

    [Fact]
    public void Every_kind_is_found_by_its_name()
    {
        foreach (var kind in SearchIndex.Kinds)
            Assert.Equal(kind, new SearchIndex([new SearchRecord(kind, "1", "Quartz", null, [])]).Find([$"the {kind.Replace('_', ' ')}"]).Found.Single().Kind);
    }

    [Fact]
    public void Half_an_emoji_where_a_text_was_cut_does_not_stop_the_search()
    {
        var index = new SearchIndex([new SearchRecord("note", "n1", "Menu", null, [new SearchField("text", "A wedding by the lake \ud83d", 0.6)])]);
        Assert.Equal("n1", index.Find(["wedding \ud83d"]).Found.Single().Id);
    }

    private static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static string[]? Texts(JsonElement e, string name) => e.TryGetProperty(name, out var list) ? list.EnumerateArray().Select(x => x.GetString()!).ToArray() : null;
    private static IEnumerable<KeyValuePair<string, int>> Numbers(JsonElement e) => e.EnumerateObject().Select(p => KeyValuePair.Create(p.Name, p.Value.GetInt32())).OrderBy(c => c.Key, StringComparer.Ordinal);
    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var value) ? value.GetString() : null;
    private static SearchRecord Record(JsonElement r) => new(Text(r, "kind")!, Text(r, "id")!, Text(r, "title")!, Text(r, "detail"),
        r.GetProperty("fields").EnumerateArray().Select(f => new SearchField(f[0].GetString()!, f[1].GetString(), f[2].GetDouble())).ToList(), Texts(r, "phones"),
        r.TryGetProperty("amounts", out var amounts) ? amounts.EnumerateArray().Select(a => a.GetDecimal()).ToList() : null,
        Text(r, "date") is { } day ? DateTime.Parse(day, System.Globalization.CultureInfo.InvariantCulture) : null, Text(r, "sameAs"), Text(r, "under"));
}
