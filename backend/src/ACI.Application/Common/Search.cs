// The same file, letter for letter, is in our other systems: change it in all of them. The examples in cases.json are its tests.
//
// It finds records by what somebody said: also when a name is spelt the way it sounds, words change places, or an ending differs.
// A system gives it what the signed-in person may see (SearchRecord) and gets the best answers back, each with a score that means
// the same in every system, so that the answers of several systems can be put into one list. No libraries, and it keeps nothing.
using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;

namespace Assistant.Search;

/// <summary>
/// One text of a record. Weight: 1 the name of the thing; 0.9 another name (company, supplier, email) — a wrong spelling counts from here up;
/// 0.85 a title that is a sentence, a number or a code (never compared by sound); 0.75 a short fact (town, job); 0.6 running text (notes, reports).
/// A field without a name is only a key: it is compared, and never shown.
/// </summary>
public readonly record struct SearchField(string Name, string? Text, double Weight);

/// <param name="SameAs">The id of a lead that became this contact: both found, only the lead is shown.</param>
/// <param name="Under">The id of what decides who may see it (the deal of a note), for an index that several people share.</param>
public sealed record SearchRecord(string Kind, string Id, string Title, string? Detail, IReadOnlyList<SearchField> Fields,
    IReadOnlyList<string?>? Phones = null, IReadOnlyList<decimal>? Amounts = null, DateTime? Date = null, string? SameAs = null, string? Under = null);

/// <param name="Fit">exact: every word is there. close: it sounds the same or has another ending. weak: only a part fits.</param>
/// <param name="Matched">The words of the record that fit: "jaquet" for "Jacket".</param>
/// <param name="Quote">The piece of text with the words that are not in the title. Other people wrote it.</param>
public sealed record SearchHit(string Kind, string Id, string Title, string? Detail, DateTime? Date, string Fit, double Score, string? Matched, string? Quote);
/// <param name="Counts">How many fit, for each kind.</param>
/// <param name="Words">Only when no answer is sure: in how many records each word of the question stands alone, so that the next search can leave the wrong one out.</param>
public sealed record SearchAnswer(IReadOnlyList<SearchHit> Found, IReadOnlyDictionary<string, int> Counts, IReadOnlyDictionary<string, int>? Words);

/// <summary>A word in all the forms it is compared in.</summary>
public sealed class Word
{
    public readonly string Raw, Plain, Fold, Stem;
    public readonly bool Number;
    internal readonly uint Letters; // which letters it has: two words that share few cannot be alike, and that is quick to see
    private Sound[]? _sounds;

    public Word(string raw)
    {
        Raw = raw.Length > 40 ? raw[..40] : raw;
        Plain = MakePlain(Raw);
        Number = Plain.Any(char.IsAsciiDigit);
        var fold = new StringBuilder(Plain.Length); // "Mueller" and "Müller" are one: ae, oe, ue count as a, o, u
        for (var i = 0; i < Plain.Length; i++)
        {
            fold.Append(Plain[i]);
            if (Plain[i] is 'a' or 'o' or 'u' && i + 1 < Plain.Length && Plain[i + 1] == 'e') i++;
        }
        Fold = fold.ToString();
        var end = Fold.Length; // without the ending: "Verträge" and "Vertrag", "brochure" and "brochures"
        while (end > 4 && Fold[end - 1] is 'e' or 'n' or 's' or 'x') end--;
        Stem = end == Fold.Length ? Fold : Fold[..end];
        foreach (var c in Fold) if (c is >= 'a' and <= 'z') Letters |= 1u << (c - 'a');
    }

    /// <summary>How it sounds with its accents and without them, worked out when it is first asked for.</summary>
    internal Sound[] Sounds => _sounds ??= Number ? [] : new[] { Sound.Of(Raw), Sound.Of(Plain) }.Where(k => k.Length > 0).Distinct().Select(k => new Sound(k)).ToArray();

    /// <summary>Lower case, no accents: "Müller" gives "muller".</summary>
    public static string MakePlain(string value)
    {
        var plain = new StringBuilder(value.Length + 2);
        foreach (var c in Texts.Tidy(value, NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            plain.Append(c switch { 'ß' => "ss", 'æ' => "ae", 'œ' => "oe", 'ø' => "o", 'ł' => "l", 'đ' or 'ð' => "d", 'þ' => "th", 'ı' => "i", _ => c.ToString() });
        }
        return plain.ToString();
    }
}

/// <summary>How a word sounds, for French, German and English at once: "Jaquet", "Jacquet" and "Jacket" are all "jaket".</summary>
internal sealed class Sound
{
    private const string Signs = "abcdefghijklmnopqrstuvwxyzSY";
    private const string Vowels = "aeiouyäöüéèêëïîíìàâãáåôóòõûùúæœø", Soft = "eiyéèêëîïíì";
    // Letters that one of the three languages speaks alike get one sign. S = sch/sh/ch, Y = eu/äu/oi. Longest first.
    private static readonly Dictionary<char, (string Letters, string Sign)[]> Table = Pairs(
        "dsch j tsch S sch S tch S chr kr cqu k eau o äu Y eu Y oi Y oy Y au o ou u oo u ee i ai e ay e ei e ey e ae e oe o ue u " +
        "sh S ch S cz S dj j zh j ck k cq k qu k ph f pf f th t dt t tz s ts s gn n gh g " +
        "ä e é e è e ê e ë e æ e ö o ô o ø o ó o ò o õ o œ o ü u û u ù u ú u ï i î i í i ì i ı i à a â a ã a á a å a " +
        "ç s ñ n ß s ł l č S ć S š S ş S ž j ğ - q k w v x ks z s h -");
    /// <summary>What it costs to hear one sound as another. Not named: 0.5 between vowels, otherwise 1.</summary>
    private static readonly (double Cost, string Pairs)[] Near = [(0.3, "ae ei iu ou eo ay eY oY uY vf ij"), (0.4, "ai ao au eu io bp dt gk sS bv jS Sk ks jg vu iY"), (0.6, "mn lr fb jv lj")];
    private static readonly double[] Swap = Costs();
    private static readonly (double Cost, uint Signs)[][] Reach = Enumerable.Range(0, Signs.Length).Select(i => Enumerable.Range(0, Signs.Length).GroupBy(j => Swap[i * Signs.Length + j]).Where(g => g.Key < 1).OrderBy(g => g.Key).Select(g => (g.Key, g.Aggregate(0u, (m, j) => m | 1u << j))).ToArray()).ToArray();

    public readonly string Key;
    private readonly byte[] _code;
    private readonly double[] _drop;
    private readonly uint _signs;

    public Sound(string key)
    {
        Key = key;
        _code = key.Select(c => (byte)Math.Max(0, Signs.IndexOf(c))).ToArray();
        // A sound left out: vowels, and the last consonant that French often does not speak, cost less. The first vowel is heard: "Claire" is not "Kohler".
        var first = Enumerable.Range(0, key.Length).FirstOrDefault(i => IsVowel(key[i]), -1);
        _drop = key.Select((c, i) => i == key.Length - 1 && c is 't' or 's' or 'd' or 'r' ? 0.3 : i == first ? 0.8 : IsVowel(c) ? 0.5 : 1).ToArray();
        foreach (var c in _code) _signs |= 1u << c;
    }

    public static string Of(string w)
    {
        var o = new StringBuilder(w.Length);
        for (var i = 0; i < w.Length;)
        {
            char c = w[i], next = i + 1 < w.Length ? w[i + 1] : '\0', third = i + 2 < w.Length ? w[i + 2] : '\0', before = i > 0 ? w[i - 1] : '\0';
            var step = 1;
            string sign;
            if (i == 0 && c == 'n' && next == 'g') (sign, step) = ("n", 2); // Nguyen
            else if (c == 'g' && next == 'u' && Soft.Contains(third)) (sign, step) = ("g", 2); // Piguet
            else if (c == 'i' && next == 'e' && !Vowels.Contains(third)) (sign, step) = ("i", 2); // Thierry, Émilie, Wiesner
            else if (c == 'c' && next is not ('h' or 'k' or 'q' or 'z')) sign = Soft.Contains(next) ? "s" : "k";
            else if (c == 'y') sign = next != '\0' && Vowels.Contains(next) && (i == 0 || !Vowels.Contains(before)) ? "j" : "i"; // York; Meyer
            else if (c == 'x' && next == '\0' && before is 'u' or 'i') sign = "s"; // Roux, Lacroix
            else if (c == 'e' && w.Length >= 4 && !Vowels.Contains(before) && (next == '\0' || (i == w.Length - 2 && next == 's' && w.Length >= 5))) sign = ""; // a mute e at the end
            else
            {
                sign = "";
                var known = false;
                if (Table.TryGetValue(c, out var groups))
                    foreach (var (letters, s) in groups)
                    {
                        if (string.CompareOrdinal(w, i, letters, 0, letters.Length) != 0) continue;
                        (sign, step, known) = (s == "-" ? "" : s, letters.Length, true);
                        break;
                    }
                if (!known) sign = c.ToString();
            }
            foreach (var s in sign) if (o.Length == 0 || o[^1] != s) o.Append(s);
            i += step;
        }
        // German speaks a last d, b, g hard: Schmid, Schmidt and Schmitt are one.
        if (w.Length >= 3 && o.Length > 0 && w[^1] is 'd' or 'b' or 'g' && o.Length > 0 && o[^1] == w[^1])
        {
            var hard = w[^1] switch { 'd' => 't', 'b' => 'p', _ => 'k' };
            o.Length--;
            if (o.Length == 0 || o[^1] != hard) o.Append(hard);
        }
        return o.ToString();
    }

    /// <summary>What it costs to hear x as y, or infinity when it is more than <paramref name="most"/>.</summary>
    public static double Distance(Sound x, Sound y, double most)
    {
        if (Floor(x, y) > most || Floor(y, x) > most) return double.PositiveInfinity;
        int n = x._code.Length, m = y._code.Length;
        Span<double> row = stackalloc double[m + 1], next = stackalloc double[m + 1];
        for (var j = 0; j < m; j++) row[j + 1] = row[j] + y._drop[j];
        for (var i = 0; i < n; i++)
        {
            double gone = x._drop[i], left = next[0] = row[0] + gone, least = left;
            var at = x._code[i] * Signs.Length;
            for (var j = 0; j < m; j++)
            {
                left = Math.Min(Math.Min(row[j] + Swap[at + y._code[j]], row[j + 1] + gone), left + y._drop[j]);
                next[j + 1] = left;
                if (left < least) least = left;
            }
            if (least > most) return double.PositiveInfinity;
            var t = row; row = next; next = t;
        }
        return row[m];
    }

    /// <summary>What the signs of x cost at the least, wherever the signs of y stand. Most words are ruled out by this.</summary>
    private static double Floor(Sound x, Sound y)
    {
        double sum = 0;
        for (var i = 0; i < x._code.Length; i++)
        {
            var least = x._drop[i];
            foreach (var (cost, signs) in Reach[x._code[i]]) { if (cost >= least) break; if ((signs & y._signs) != 0) { least = cost; break; } }
            sum += least;
        }
        return sum - 1e-9;
    }

    private static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u' or 'Y';
    private static Dictionary<char, (string, string)[]> Pairs(string s) => s.Split(' ').Chunk(2).Select(p => (p[0], p[1])).GroupBy(p => p.Item1[0]).ToDictionary(g => g.Key, g => g.OrderByDescending(p => p.Item1.Length).ToArray());
    private static double[] Costs()
    {
        var n = Signs.Length;
        var costs = new double[n * n];
        for (var i = 0; i < n; i++) for (var j = 0; j < n; j++) costs[i * n + j] = i == j ? 0 : IsVowel(Signs[i]) && IsVowel(Signs[j]) ? 0.5 : 1;
        foreach (var (cost, pairs) in Near) foreach (var p in pairs.Split(' ')) costs[Signs.IndexOf(p[0]) * n + Signs.IndexOf(p[1])] = costs[Signs.IndexOf(p[1]) * n + Signs.IndexOf(p[0])] = cost;
        return costs;
    }
}

public static class Alike
{
    public const double Least = 0.72; // less alike than this says nothing

    /// <summary>
    /// How alike two words are, 0 to 1. <paramref name="name"/>: r stands in a name, where a wrong spelling is likely. In running text only
    /// another ending, a part of a compound word, one typing mistake in a long word or the very same sound count: every text has some word
    /// that sounds a little like any name ("Hofer" and "offer").
    /// </summary>
    public static double Of(Word q, Word r, bool name, double floor = Least)
    {
        if (q.Plain == r.Plain) return 1;
        if (q.Number || r.Number) return 0; // "T-415" is not nearly "T-416"
        if (q.Fold == r.Fold) return 0.99;
        int a = q.Fold.Length, b = r.Fold.Length, shorter = Math.Min(a, b), longer = Math.Max(a, b);
        if (shorter == 0) return 0;
        double best = 0;
        if (shorter >= 4 && q.Stem == r.Stem) best = 0.94;
        if (a >= (name ? 3 : 4) && r.Fold.StartsWith(q.Fold, StringComparison.Ordinal)) best = Math.Max(best, 0.74 + 0.2 * a / b); // the start of a word
        if (q.Stem.Length >= 5 && r.Stem.Length >= q.Stem.Length + 3 && (r.Stem.EndsWith(q.Stem, StringComparison.Ordinal) || (!name && r.Stem.StartsWith(q.Stem, StringComparison.Ordinal)))) best = Math.Max(best, 0.88); // a part of a German compound word
        else if (r.Stem.Length >= 5 && q.Stem.Length >= r.Stem.Length + 3) best = Math.Max(best, q.Stem.StartsWith(r.Stem, StringComparison.Ordinal) ? 0.85 : q.Stem.EndsWith(r.Stem, StringComparison.Ordinal) ? 0.78 : 0); // the other way round: "Reinigungsfirma" fits "Reinigung" a little, "Stromrechnung" fits "Rechnung" less
        if (best < 0.95 && (name || q.Fold[0] == r.Fold[0]))
            foreach (var x in q.Sounds)
                foreach (var y in r.Sounds)
                {
                    int lx = x.Key.Length, ly = y.Key.Length, n = Math.Max(lx, ly);
                    var same = lx == ly && x.Key == y.Key;
                    if (!name) { if (same && n >= 5) best = Math.Max(best, 0.9); continue; }
                    if (same) { best = Math.Max(best, n >= 4 ? 0.96 : n == 3 ? 0.93 : 0.8); continue; }
                    var least = floor < Least ? floor : n <= 3 ? 0.85 : n == 4 ? 0.8 : Least; // short words need to be more alike
                    if (floor >= Least && Math.Abs(lx - ly) > 0.5 * n) continue;
                    var s = 1 - Sound.Distance(x, y, (1 - least) * n) / n;
                    if (s >= least) best = Math.Max(best, n <= 4 ? Math.Min(0.85, s * 0.96) : s * 0.96);
                }
        if (best < 0.9 && shorter >= (name ? 5 : 6))
        {
            var most = !name ? 1 : longer >= 9 ? 3 : longer >= 6 ? 2 : 1;
            // A letter that only one of them has is a mistake each.
            var d = longer - shorter > most || BitOperations.PopCount(q.Letters & ~r.Letters) > most || BitOperations.PopCount(r.Letters & ~q.Letters) > most ? int.MaxValue : Letters(q.Fold, r.Fold, most);
            if (d <= most) best = Math.Max(best, (1 - (double)d / longer) * 0.98);
        }
        return best >= floor ? best : 0;
    }

    /// <summary>Letters typed wrong, left out, added, or two of them changed places.</summary>
    private static int Letters(string a, string b, int most)
    {
        var m = b.Length + 1;
        Span<int> before = stackalloc int[m], row = stackalloc int[m], next = stackalloc int[m];
        for (var j = 0; j < m; j++) row[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            var least = next[0] = i;
            for (var j = 1; j < m; j++)
            {
                var v = Math.Min(Math.Min(row[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1), row[j] + 1), next[j - 1] + 1);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1]) v = Math.Min(v, before[j - 2] + 1);
                next[j] = v;
                if (v < least) least = v;
            }
            if (least > most) return int.MaxValue;
            var t = before; before = row; row = next; next = t;
        }
        return row[m - 1];
    }
}

/// <summary>What somebody said, in parts: words, numbers (a phone, an amount), and words that name a kind of record or a time.</summary>
internal sealed partial class Question
{
    /// <summary>
    /// Main: every one of these has to fit for a sure answer. Same: other words that count as this one ("Genf" for "Genève").
    /// Kinds, Day, Month, Year: a record of this kind, or of this time, fits as well.
    /// </summary>
    internal sealed class Part
    {
        public Word? Word;
        public string? Digits;
        public decimal Value;
        public double Weight = 1;
        public bool Main = true;
        public HashSet<string>? Same;
        public string[] Kinds = [];
        public int Day, Month, Year;

        public Part Hint() { Main = false; Weight = 0.4; return this; }
        /// <summary>Whether this word stands there, surely.</summary>
        public bool Fits(Word w, bool name) => Word is not null && (Same?.Contains(w.Plain) == true || Alike.Of(Word, w, name) >= SearchIndex.Sure);
        public bool Fits(DateTime? date) => (Day | Month | Year) != 0 && date is { } d && (Day == 0 || Day == d.Day) && (Month == 0 || Month == d.Month) && (Year == 0 || Year == d.Year);
    }

    public readonly List<Part> Parts = [];
    /// <summary>The e-mail addresses in it. The words of one say little alone: "claire.morel" stands in several people's.</summary>
    public readonly IReadOnlyList<string> Addresses;

    // Words that say nothing alone. They count a little when they fit ("von Arx"), and nothing has to match them. Compared as they are written: "schon" is one, Mrs Schön is not.
    private static readonly HashSet<string> Light = new("""
        a an the of to in on at by for from with and or as so but if then than not no is was were are am be been has have had do does did done can could would should must will who whom whose which what when where why how that this these those it its he she they we i you me him them us my our his her their
        one someone somebody everybody everyone nobody people person guy man woman lady there about much many more also only just still again please thanks hello okay ok called named works working worked lives living lived comes came goes went got gets knows know said says told tell want wants wanted ask asks asked asking like likes need needs needed look looking find show give search everything anything all any some mr mrs ms dr
        l d j s c n m t y qu quelqu le la les un une des du de au aux en et ou où mais si comme ne pas plus très tres tout tous toute toutes a à ai as avons ont avait est sont était sera être etre avoir fait faire dans sur pour par avec sans chez ce cet cette ces qui que quoi dont quand comment combien pourquoi quel quelle quels quelles celui celle ceux son sa ses leur leurs mon ma mes notre nos il elle ils elles je tu nous vous lui eux moi toi aussi encore déjà deja seulement
        peut peux doit dois veut voulait demande cherche appelle appelé appelée nommé nommée travaille habite vient dit merci bonjour monsieur madame gens phone telephone number mobile numéro numero téléphone nummer telefon telefonnummer handy handynummer
        der die das den dem ein eine einen einem einer eines und oder aber wenn als wie was wo wann warum nicht kein keine ist sind war hat haben hatte habe wird werden wurde kann können muss soll im am auf aus bei beim mit nach von vom vor zu zum zur für fur über uber um wer wen wem welche welcher welches dieser diese dieses diejenige derjenige er sie es wir ihr ich du ihm ihn ihnen uns mich dich sich mein meine sein seine ihre unser alle alles auch nur noch schon viel viele
        jemand leute heisst heißt arbeitet wohnt lebt kommt kam sagt gesagt will wollte möchte mochte sucht bitte danke hallo frau herr herrn familie familien family famille familles famiglia mme mmes mlle prof professeur professor maître maitre st ste saint sainte sankt sa ag gmbh sarl sàrl ltd inc llc cie co fils söhne soehne chf eur usd fr franken francs euro euros
        """.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);
    // Closed lists in which French, German and English have their own words. Open ones (wedding, mariage, Hochzeit) are Claude's work: it asks with several wordings.
    // Words that name a kind of record: "newsletter about the garden" looks for a newsletter, and "facture" also finds "Rechnung".
    private static readonly Dictionary<string, HashSet<string>> KindWords = new()
    {
        ["colleague"] = Set("colleague colleagues employee employees collègue collègues employé employée employés mitarbeiter mitarbeiterin mitarbeitende kollege kollegin kollegen"),
        ["member"] = Set("member members membre membres mitglied mitglieder"),
        ["applicant"] = Set("waitlist waiting-list applicant applicants application applications candidate candidates candidat candidats candidature candidatures warteliste bewerber bewerberin bewerbung bewerbungen"),
        ["lead"] = Set("lead leads prospect prospects interessent interessentin interessenten"), ["contact"] = Set("contact contacts kontakt kontakte"),
        ["company"] = Set("company companies entreprise entreprises société sociétés firma firmen unternehmen"), ["entity"] = Set("company companies entity entities entreprise entreprises société sociétés entité entités firma firmen unternehmen gesellschaft gesellschaften"),
        ["project"] = Set("project projects projet projets projekt projekte"), ["deal"] = Set("deal deals affaire affaires geschäft geschäfte"), ["contract"] = Set("contract contracts contrat contrats vertrag verträge"),
        ["event"] = Set("event events événement événements anlass anlässe veranstaltung veranstaltungen"),
        ["private_event"] = Set("event events événement événements anlass anlässe veranstaltung veranstaltungen private-event private-events événement-privé événements-privés privatanlass privatanlässe"),
        ["booking"] = Set("booking bookings reservation reservations réservation réservations reservierung reservierungen buchung buchungen"), ["space"] = Set("space spaces room rooms espace espaces salle salles raum räume saal säle"),
        ["meeting"] = Set("meeting meetings appointment appointments rendez-vous réunion réunions treffen termin termine sitzung sitzungen besprechung besprechungen"),
        ["payment"] = Set("payment payments invoice invoices bill bills transfer transfers facture factures paiement paiements virement virements rechnung rechnungen zahlung zahlungen überweisung überweisungen"),
        ["expense"] = Set("expense expenses receipt receipts dépense dépenses frais note spesen ausgabe ausgaben beleg belege quittung quittungen"),
        ["request"] = Set("request requests demandes antrag anträge absence absences abwesenheit abwesenheiten holiday holidays vacation vacations vacances congé congés ferien urlaub overtime überstunden télétravail home-office"),
        ["report"] = Set("report reports rapport rapports bericht berichte"), ["follow_up"] = Set("follow-up follow-ups action actions suivi suivis pendenz pendenzen"), ["task"] = Set("task tasks tâche tâches aufgabe aufgaben"),
        ["newsletter"] = Set("newsletter newsletters infolettre infolettres rundbrief rundbriefe"), ["message"] = Set("message messages nachricht nachrichten"), ["note"] = Set("note notes notiz notizen"),
        ["call"] = Set("call calls appel appels anruf anrufe telefonat telefonate"), ["email"] = Set("e-mail e-mails mail mails courriel courriels"),
    };
    private static readonly HashSet<string>[] Towns = Sets("""
        genève geneva genf ginevra|bâle basel basle|berne bern|lucerne luzern|fribourg freiburg|neuchâtel neuenburg|sion sitten|soleure solothurn|gall gallen|bienne biel|thoune thun|coire chur|winterthour winterthur|schaffhouse schaffhausen|delémont delsberg|porrentruy pruntrut|morat murten|sierre siders|viège visp|brigue brig|zoug zug|valais wallis|vaud waadt
        |grisons graubünden|tessin ticino|argovie aargau|thurgovie thurgau|suisse schweiz switzerland svizzera|allemagne deutschland germany|france frankreich|italie italien italy italia|autriche österreich austria|milan mailand milano|munich münchen|cologne köln|vienne wien vienna|venise venedig venice|londres london|léman genfersee
        """);
    private static readonly HashSet<string>[] Months = Sets("january janvier januar|february février februar|march mars märz|april avril|may mai|june juin juni|july juillet juli|august août|september septembre|october octobre oktober|november novembre|december décembre dezember");

    private static HashSet<string> Set(string words) => words.Replace("-", "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Word.MakePlain).ToHashSet(StringComparer.Ordinal);
    private static HashSet<string>[] Sets(string groups) => groups.Split('|').Select(Set).ToArray();
    private static bool IsKind(string plain) => KindWords.Values.Any(k => k.Contains(plain));
    public static bool IsLight(string raw) => Light.Contains(raw);

    [GeneratedRegex(@"(?:\+|\b)[0-9][0-9\s./()\-]{5,}[0-9]")] internal static partial Regex Phone();
    // Not in a longer row of numbers: "06.12.34.56.78" is a phone. "1.3.2026/8.3.2026" are two dates.
    [GeneratedRegex(@"(?<![0-9]|(?<![0-9]{3})[0-9][./])(?:([0-9]{1,2})[./]([0-9]{1,2})[./]([0-9]{4}|[0-9]{2}(?![./][0-9]))|([0-9]{4})-([0-9]{2})-([0-9]{2}))(?![0-9])")] private static partial Regex Date();
    [GeneratedRegex(@"[0-9]{1,3}(?:['’\u00a0\u202f ][0-9]{3})+(?:[.,][0-9]{1,2})?|[0-9]+[.,][0-9]{1,2}(?![0-9])")] private static partial Regex Amount();
    [GeneratedRegex(@"([\p{L}\p{N}._+-]+)@([\p{L}\p{N}.-]+)")] private static partial Regex Email();
    [GeneratedRegex(@"§([0-9]+)§|[\p{L}\p{N}]+")] private static partial Regex Pieces();
    [GeneratedRegex(@"^[0-9]{3,}$")] private static partial Regex Whole();
    [GeneratedRegex(@"^([0-9]{1,2})(st|nd|rd|th|er|e)?$")] private static partial Regex DayOfMonth();

    public static IEnumerable<string> AddressesIn(string text) => Email().Matches(text).Select(m => m.Value.TrimEnd('.', '-'));
    public static string Digits(string s) => new(s.Replace("(0)", "").Where(char.IsAsciiDigit).ToArray());
    private static int Int(Group g) => int.Parse(g.ValueSpan, CultureInfo.InvariantCulture);

    public Question(string text)
    {
        var taken = new List<Part>();
        var domains = new HashSet<string>(StringComparer.Ordinal);
        string Keep(params Part[] parts) => string.Concat(parts.Select(p => { taken.Add(p); return $" §{taken.Count - 1}§ "; }));
        string Number(string m)
        {
            var digits = Digits(m);
            var bare = new string(m.Where(c => c is not ('\'' or '’' or '\u00a0' or '\u202f') && !char.IsWhiteSpace(c)).ToArray()).Replace(',', '.');
            return Keep(new Part { Digits = digits, Value = decimal.TryParse(bare, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? d : 0 });
        }
        var rest = Texts.Tidy(text).ToLowerInvariant();
        if (rest.Length > 200) rest = rest[..200];
        Addresses = AddressesIn(rest).ToList();
        rest = Email().Replace(rest.Replace('§', ' '), m => { domains.UnionWith(Texts.Words(m.Groups[2].Value)); return $"{m.Groups[1].Value} {m.Groups[2].Value}"; });
        rest = Date().Replace(rest, m =>
        {
            var iso = m.Groups[4].Success;
            var year = Int(m.Groups[iso ? 4 : 3]);
            return Keep(new Part { Day = Int(m.Groups[iso ? 6 : 1]) }.Hint(), new Part { Month = Int(m.Groups[iso ? 5 : 2]) }.Hint(), new Part { Year = year < 100 ? 2000 + year : year }.Hint());
        });
        rest = Phone().Replace(rest, m => Digits(m.Value).Length >= 7 ? Number(m.Value) : m.Value);
        rest = Amount().Replace(rest, m => Number(m.Value));
        var pieces = Pieces().Matches(rest);
        for (var i = 0; i < pieces.Count; i++)
        {
            if (pieces[i].Groups[1] is { Success: true } kept) { Parts.Add(taken[Int(kept)]); continue; }
            var said = pieces[i].Value;
            if (i + 1 < pieces.Count && IsKind(Word.MakePlain(said + pieces[i + 1].Value))) said += pieces[++i].Value; // "rendez-vous", "follow up", "private event" are one word
            var p = new Part { Word = new Word(said) };
            var plain = p.Word.Plain;
            Parts.Add(p);
            if (Light.Contains(said) || domains.Contains(said)) { p.Main = false; p.Weight = 0.1; continue; }
            var kinds = KindWords.Where(k => k.Value.Contains(plain)).Select(k => k.Key).ToArray();
            if (kinds.Length > 0) { p.Hint().Kinds = kinds; p.Same = kinds.SelectMany(k => KindWords[k]).ToHashSet(StringComparer.Ordinal); continue; }
            var month = Array.FindIndex(Months, x => x.Contains(plain)) + 1;
            if (month > 0) { p.Hint().Month = month; p.Same = Months[month - 1]; continue; }
            p.Same = Array.Find(Towns, x => x.Contains(plain));
            if (Whole().IsMatch(said) && decimal.TryParse(said, NumberStyles.None, CultureInfo.InvariantCulture, out var n))
            {
                (p.Digits, p.Value) = (said, n);
                if (said.Length == 4 && n is >= 1900 and < 2100) p.Hint().Year = (int)n;
            }
        }
        // "15 March", "March 15th": the day beside a month is part of the date.
        for (var i = 0; i < Parts.Count; i++)
            if (Parts[i] is { Month: > 0, Word: not null })
                foreach (var beside in new[] { i - 1, i + 1 })
                    if (beside >= 0 && beside < Parts.Count && Parts[beside].Word is { } w && DayOfMonth().Match(w.Raw) is { Success: true } day && Int(day.Groups[1]) <= 31) Parts[beside].Hint().Day = Int(day.Groups[1]);
        if (!Parts.Any(p => p.Main)) // only "newsletter", "payments in March", or only "de": then this is the thing itself
        {
            bool hints = Parts.Any(p => p.Weight > 0.1), kind = Parts.Any(p => p.Kinds.Length > 0);
            foreach (var p in Parts.Where(p => p.Word is null ? kind : p.Weight > 0.1 || !hints))
            {
                (p.Main, p.Weight) = (true, 1);
                if (!kind) p.Day = p.Month = p.Year = 0;
            }
        }
        for (int i; Parts.Count > 10 && (i = Parts.FindIndex(p => p.Weight <= 0.1)) >= 0;) Parts.RemoveAt(i); // of a long question the little words go first: the name often stands at the end
        if (Parts.Count > 10) Parts.RemoveRange(10, Parts.Count - 10);
    }
}

internal static partial class Texts
{
    [GeneratedRegex(@"[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]|\uFFFE")] private static partial Regex Broken();

    /// <summary>Every accent written the same way. Half an emoji, left where somebody cut a text, would make this fail.</summary>
    public static string Tidy(string text, NormalizationForm form = NormalizationForm.FormC) => Broken().Replace(text, " ").Normalize(form);

    /// <summary>The words of a text (letters and digits), in lower case.</summary>
    public static List<string> Words(string text)
    {
        var lower = Tidy(text).ToLowerInvariant();
        var words = new List<string>();
        for (var i = 0; i < lower.Length;)
        {
            if (!char.IsLetterOrDigit(lower[i])) { i++; continue; }
            var from = i;
            while (i < lower.Length && char.IsLetterOrDigit(lower[i])) i++;
            words.Add(lower[from..i]);
        }
        return words;
    }
}

/// <summary>What one person may see, ready to be asked. Build it from the lists, ask it, and throw it away or keep it for a minute.</summary>
public sealed class SearchIndex
{
    internal const double Sure = 0.86;
    private const double Exact = 0.99, Perhaps = 0.77, Anchor = 0.93, Name = 0.9, Title = 0.85, Short = 0.75, SameWord = 0.99, KindOrTime = 0.9;
    private const int Each = 4, Weak = 5;
    /// <summary>All the kinds there are, in whichever of our systems. With the same score, people come first, then companies and work, then texts.</summary>
    public static IReadOnlyList<string> Kinds => Order;
    private static readonly string[] Order = ["colleague", "member", "lead", "contact", "company", "entity", "project", "deal", "contract", "applicant", "event", "private_event", "booking", "space", "meeting", "payment", "expense", "request", "report", "follow_up", "task", "newsletter", "message", "note", "call", "email"];

    /// <param name="Joined">A short word and the next one: "de Weck" is also "deweck".</param>
    private readonly record struct Post(int Record, short Field, bool Joined, bool IsName);
    private readonly record struct Place(double Like, int Field, string? Word = null);
    private sealed class Entry(Word word) { public readonly Word Word = word; public readonly bool Light = Question.IsLight(word.Raw); public readonly List<Post> Posts = new(1); }

    private readonly IReadOnlyList<SearchRecord> _records;
    private readonly Dictionary<string, Entry> _words = new(StringComparer.Ordinal);
    private readonly List<Entry> _letters = []; // the words without digits: only these can be like another
    private readonly Dictionary<string, List<int>> _phones = new(StringComparer.Ordinal);
    private readonly Dictionary<decimal, List<int>> _amounts = [];

    public SearchIndex(IReadOnlyList<SearchRecord> records)
    {
        _records = records;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var r = 0; r < records.Count; r++)
        {
            for (var f = 0; f < records[r].Fields.Count; f++)
            {
                var (_, text, weight) = records[r].Fields[f];
                if (string.IsNullOrWhiteSpace(text)) continue;
                var words = Texts.Words(text);
                seen.Clear();
                void Add(string w, bool joined = false)
                {
                    if (!seen.Add(w)) return;
                    if (!_words.TryGetValue(w, out var entry)) { _words[w] = entry = new Entry(new Word(w)); if (!entry.Word.Number) _letters.Add(entry); }
                    entry.Posts.Add(new Post(r, (short)f, joined, weight >= Name));
                }
                foreach (var w in words) Add(w);
                if (weight >= Name) for (var i = 0; i + 1 < words.Count; i++) if (words[i].Length <= 3 && words[i + 1].Length >= 3 && !words[i].Any(char.IsAsciiDigit) && !words[i + 1].Any(char.IsAsciiDigit)) Add(words[i] + words[i + 1], true);
                if (weight >= Short) foreach (Match m in Question.Phone().Matches(text)) Add(Question.Digits(m.Value)); // "2026-0142-77"
            }
            foreach (var p in records[r].Phones ?? [])
                if (p is not null && Question.Digits(p) is { Length: >= 7 } d) Push(_phones, d.Length > 9 ? d[^9..] : d, r);
            foreach (var a in records[r].Amounts ?? []) { Push(_amounts, a, r); if (a != decimal.Truncate(a)) Push(_amounts, decimal.Truncate(a), r); }
        }
    }

    internal int WordCount => _words.Count;

    private static void Push<TKey>(Dictionary<TKey, List<int>> map, TKey key, int value) where TKey : notnull
    {
        if (map.TryGetValue(key, out var list)) list.Add(value); else map[key] = [value];
    }

    /// <summary>
    /// The best answers. <paramref name="wordings"/>: the same thing said in several ways ("wedding", "mariage", "Hochzeit"): each is asked
    /// alone, and the best answer of a record counts. <paramref name="visible"/>: whether this person may see a record; the others are not found, not
    /// counted and not hinted at.
    /// </summary>
    public SearchAnswer Find(IReadOnlyList<string> wordings, int most = 10, Func<SearchRecord, bool>? visible = null)
    {
        var alone = new Dictionary<string, int>(StringComparer.Ordinal);
        var questions = Questions(wordings);
        var all = Best(questions, visible, alone).ToList();
        if (all.Any(h => h.Value.Fit != "weak")) all.RemoveAll(h => h.Value.Fit == "weak"); // weak ones only when there is nothing better
        var leads = all.Where(h => h.Value.Kind == "lead").Select(h => h.Value.Id).ToHashSet(StringComparer.Ordinal);
        all.RemoveAll(h => _records[h.Key].SameAs is { } lead && leads.Contains(lead)); // the contact that a lead became is the same person
        all.Sort((a, b) => Compare(a.Value, b.Value));
        // At most four of a kind while another kind waits, and of weak ones not five times the same name; then the places left are filled in order.
        var weak = all.Count > 0 && all[0].Value.Fit == "weak";
        if (weak) most = Math.Min(most, Weak);
        var alike = new Dictionary<string, int>(StringComparer.Ordinal);
        var taken = new HashSet<int>();
        foreach (var (record, hit) in all)
        {
            var key = weak ? hit.Matched ?? "" : hit.Kind;
            if ((alike[key] = alike.GetValueOrDefault(key) + 1) <= (weak ? 1 : Each) && taken.Count < most) taken.Add(record);
        }
        foreach (var (record, _) in all) if (taken.Count < most) taken.Add(record);
        return new SearchAnswer(
            all.Where(h => taken.Contains(h.Key)).Select(h => h.Value with { Quote = Quote(_records[h.Key], questions) }).ToList(),
            all.GroupBy(h => h.Value.Kind).ToDictionary(g => g.Key, g => g.Count()), all.Count > 0 && !weak ? null : alone);
    }

    /// <summary>For the words that narrow a list: the ids of all records that surely fit. Say the kind with <paramref name="visible"/>.</summary>
    public HashSet<string> Fitting(IReadOnlyList<string> wordings, Func<SearchRecord, bool>? visible = null) =>
        Best(Questions(wordings), visible, []).Values.Where(h => h.Fit != "weak").Select(h => h.Id).ToHashSet(StringComparer.Ordinal);

    private static List<Question> Questions(IReadOnlyList<string> wordings) => wordings.Where(w => !string.IsNullOrWhiteSpace(w)).Take(6).Select(w => new Question(w)).ToList();

    /// <summary>Every record that fits one of the wordings, with its best one. A wording after the first counts a little less.</summary>
    private Dictionary<int, SearchHit> Best(List<Question> questions, Func<SearchRecord, bool>? visible, Dictionary<string, int> alone)
    {
        var open = visible is null ? null : _records.Select(visible).ToArray();
        var best = new Dictionary<int, SearchHit>();
        for (var i = 0; i < questions.Count; i++)
            foreach (var (record, found) in One(questions[i], open, alone))
            {
                var hit = i == 0 ? found : found with { Score = Round(found.Score - 0.03) };
                if (!best.TryGetValue(record, out var b) || Compare(hit, b) < 0) best[record] = hit;
            }
        return best;
    }

    private static double Round(double v) => Math.Round(v * 1000, MidpointRounding.AwayFromZero) / 1000;
    private static int Compare(SearchHit a, SearchHit b)
    {
        var c = (a.Fit == "weak").CompareTo(b.Fit == "weak");
        if (c == 0) c = b.Score.CompareTo(a.Score);
        if (c == 0) c = Array.IndexOf(Order, a.Kind).CompareTo(Array.IndexOf(Order, b.Kind));
        if (c == 0) c = Nullable.Compare(b.Date, a.Date);
        if (c == 0) c = string.CompareOrdinal(a.Title, b.Title);
        return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
    }

    /// <summary>For one part of the question: the best place in every record that has it. two: these are two words of the question as one.</summary>
    private Dictionary<int, Place> Places(Question.Part part, bool two)
    {
        var best = new Dictionary<int, Place>();
        void Put(int record, double like, int field, string? word = null) { if (!best.TryGetValue(record, out var b) || like > b.Like) best[record] = new Place(like, field, word); }
        if (part.Digits is { } digits)
        {
            if (digits.Length >= 7) { var end = digits.Length > 9 ? digits[^9..] : digits; foreach (var (phone, records) in _phones) if (phone.EndsWith(end, StringComparison.Ordinal)) foreach (var r in records) Put(r, 1, -1); }
            if (_amounts.TryGetValue(part.Value, out var same)) foreach (var r in same) Put(r, 1, -1);
            if (_words.TryGetValue(digits, out var entry)) foreach (var p in entry.Posts) Put(p.Record, 1, p.Field);
        }
        if (part.Word is not { } q) return best;
        if (part.Weight < 0.4) // "von" says something in "von Arx", nothing in a note: little words as they are written, and only in names
        {
            if (_words.TryGetValue(q.Raw, out var little)) foreach (var p in little.Posts) if (p.IsName) Put(p.Record, p.Joined ? 0.99 : 1, p.Field);
            return best;
        }
        if (q.Number) // "T-415" is not nearly "T-416"
        {
            if (_words.TryGetValue(q.Raw, out var same)) foreach (var p in same.Posts) Put(p.Record, 1, p.Field, Shown(p) ? same.Word.Plain : null);
            return best;
        }
        foreach (var entry in _letters)
        {
            if (two && entry.Word.Fold.Length < q.Fold.Length - 4) continue;
            if (entry.Light && entry.Word.Plain != q.Plain) continue; // "Win" is not "von"
            var other = part.Same?.Contains(entry.Word.Plain) == true ? SameWord : 0;
            double named = -1, text = -1;
            foreach (var p in entry.Posts)
            {
                if (two && p.Joined) continue; // "de Weck" is found word by word
                var like = p.IsName ? (named < 0 ? named = Math.Max(other, Alike.Of(q, entry.Word, true)) : named) : text < 0 ? text = Math.Max(other, Alike.Of(q, entry.Word, false)) : text;
                if (like > 0 && !(two && like < Sure)) Put(p.Record, p.Joined ? like * 0.99 : like, p.Field, Shown(p) ? entry.Word.Plain : null);
            }
        }
        if (!two) foreach (var p in Halves(q.Raw)) Put(p.Record, 0.99, p.Field, Shown(p) ? q.Plain : null);
        return best;
    }

    /// <summary>Whether the words of this place may be told: a field without a name is only a key.</summary>
    private bool Shown(Post p) => _records[p.Record].Fields[p.Field].Name.Length > 0;

    /// <summary>"Bellerive" for "Belle Rive", "Bluehouse" for "Blue House": the word cut in two, where the two stand side by side.</summary>
    private IEnumerable<Post> Halves(string q)
    {
        for (var i = 3; q.Length >= 7 && i <= q.Length - 3; i++)
        {
            string a = q[..i], b = q[i..];
            if (!_words.TryGetValue(a, out var first) || !_words.TryGetValue(b, out var then)) continue;
            var beside = then.Posts.Where(p => !p.Joined).Select(p => (p.Record, p.Field)).ToHashSet();
            foreach (var p in first.Posts)
            {
                if (p.Joined || !beside.Contains((p.Record, p.Field))) continue;
                var (_, text, weight) = _records[p.Record].Fields[p.Field];
                if (weight < Short) continue;
                var words = Texts.Words(text!);
                if (Enumerable.Range(0, words.Count - 1).Any(k => words[k] == a && words[k + 1] == b)) yield return p;
            }
        }
    }

    /// <param name="Least">How well the worst of the important words fits.</param>
    /// <param name="Field">-2 nothing yet, -3 in several fields.</param>
    private readonly record struct State(double Sum, double Least, double Like, int Hit, int Anchors, int Field, string Matched);

    private Dictionary<int, SearchHit> One(Question question, bool[]? open, Dictionary<string, int> alone)
    {
        var parts = question.Parts;
        var found = new Dictionary<int, SearchHit>();
        if (parts.Count == 0) return found;
        var single = parts.Select(p => Places(p, false)).ToList();
        var pair = parts.Select((p, i) => p.Word is { } a && i + 1 < parts.Count && parts[i + 1].Word is { } b && (p.Weight > 0.1 || parts[i + 1].Weight > 0.1) ? Places(new Question.Part { Word = new Word(a.Raw + b.Raw) }, true) : null).ToList();
        var records = new HashSet<int>();
        for (var i = 0; i < parts.Count; i++) { if (parts[i].Main) records.UnionWith(single[i].Keys); if (pair[i] is { } two) records.UnionWith(two.Keys); if (parts[i] is { Main: true, Kinds.Length: > 0 }) for (var r = 0; r < _records.Count; r++) if (parts[i].Kinds.Contains(_records[r].Kind)) records.Add(r); }
        if (open is not null) records.RemoveWhere(r => !open[r]);
        for (var i = 0; i < parts.Count; i++) if (parts[i] is { Main: true, Kinds.Length: 0 } p && (p.Word?.Raw ?? p.Digits) is { } said) alone[said] = single[i].Count(x => x.Value.Like >= Sure && (open is null || open[x.Key]));
        int need = parts.Count(p => p.Main);
        var weight = parts.Sum(p => p.Weight < 0.4 ? 0 : p.Weight); // the little words can only add
        var states = new State[parts.Count + 1];
        var asked = parts.Concat(parts.Zip(parts.Skip(1)).Where(p => p.First.Word is not null && p.Second.Word is not null).Select(p => new Question.Part { Word = new Word(p.First.Word!.Raw + p.Second.Word!.Raw) })).ToList();
        var known = new Dictionary<(object, Word), double>();
        double Once(object q, Word t, Func<double> compare) { if (!known.TryGetValue((q, t), out var like)) known[(q, t)] = like = compare(); return like; }
        foreach (var record in records)
        {
            var r = _records[record];
            State Step(State from, Place at, double partWeight, int main)
            {
                var w = at.Field < 0 ? 1 : r.Fields[at.Field].Weight; // a hit in a note is nearly as good as one in a name
                return new State(from.Sum + partWeight * at.Like * (0.85 + 0.15 * w), main > 0 ? Math.Min(from.Least, at.Like) : from.Least, from.Like + main * at.Like, from.Hit + (at.Like > 0 ? main : 0),
                    from.Anchors + (at.Like >= Anchor && w >= Title ? main : 0), at.Like <= 0 ? from.Field : from.Field is -2 || from.Field == at.Field ? at.Field : -3,
                    main > 0 && at.Word is { } word ? $"{from.Matched} {word}" : from.Matched);
            }
            // The best reading of the question: word by word, or two words as one.
            states[0] = new State(0, 1, 0, 0, 0, -2, "");
            for (var i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                var at = single[i].GetValueOrDefault(record, new Place(0, -1));
                if (p.Kinds.Contains(r.Kind)) at = new Place(p.Main ? 1 : Math.Max(KindOrTime, at.Like), -1);
                else if (at.Like < KindOrTime && p.Fits(r.Date)) at = new Place(KindOrTime, -1);
                var best = Step(states[i], at, p.Weight, p.Main ? 1 : 0);
                if (i > 0 && pair[i - 1] is { } joined && joined.TryGetValue(record, out var both))
                {
                    var two = Step(states[i - 1], both with { Like = both.Like * 0.99 }, parts[i - 1].Weight + p.Weight, (parts[i - 1].Main ? 1 : 0) + (p.Main ? 1 : 0));
                    if (two.Sum > best.Sum) best = two;
                }
                states[i + 1] = best;
            }
            var s = states[parts.Count];
            var sure = s.Hit == need && s.Least >= Sure && question.Addresses.All(a => r.Fields.Any(f => f.Text is { } text && Question.AddressesIn(text).Contains(a, StringComparer.OrdinalIgnoreCase)));
            // Weak ones: every word fits a little; or half of the words fit well and stand in a name or a title ("Xaver Jaquet": the Jaquets); or two words and half of a longer sentence.
            if (s.Hit == 0 || (!sure && !(s.Hit == need && s.Like / need >= Perhaps) && !(s.Anchors >= need * 0.5) && !(s.Hit >= 2 && s.Hit >= need * 0.5))) continue;
            var title = Texts.Words(r.Title).Where(w => !Question.IsLight(w)).Select(w => _words.TryGetValue(w, out var e) ? e.Word : new Word(w)).ToList();
            bool Both(Word? q, int i) => q is not null && i >= 0 && i + 1 < title.Count && q.Plain.Length == title[i].Plain.Length + title[i + 1].Plain.Length && q.Plain == title[i].Plain + title[i + 1].Plain; // "Bluehouse"
            var named = title.Count == 0 ? 0 : (double)title.Where((t, i) => asked.Any(q => Once(q, t, () => q.Fits(t, true) ? 1 : 0) > 0 || Both(q.Word, i) || Both(q.Word, i - 1))).Count() / title.Count; // "Blue House" is Blue House before it is Blue House Garden
            // Of all the Catherines, the one whose other name sounds nearest comes first, even when it is too far off to count.
            var near = 0d;
            if (s.Hit < need) for (var i = 0; i < parts.Count; i++) if (parts[i] is { Word: { } q, Main: true } && !single[i].ContainsKey(record)) foreach (var t in title) near = Math.Max(near, Once(q, t, () => Alike.Of(q, t, true, 0.01)));
            var score = s.Sum / weight + 0.06 * named + 0.08 * near + (s.Field >= -1 ? 0.02 : 0);
            found[record] = new SearchHit(r.Kind, r.Id, r.Title, r.Detail, r.Date, !sure ? "weak" : s.Least >= Exact ? "exact" : "close", Round(score), s.Matched.Length > 0 ? s.Matched.Trim() : null, null);
        }
        return found;
    }

    /// <summary>The piece of text with the words that are not in the title.</summary>
    private static string? Quote(SearchRecord r, List<Question> questions)
    {
        var title = Texts.Words(r.Title).Select(w => new Word(w)).ToList();
        var asked = questions.SelectMany(q => q.Parts).Where(p => p.Word is not null && p.Weight > 0.1 && !title.Any(t => p.Fits(t, true))).ToList();
        if (asked.Count == 0) return null;
        (int Hits, string Name, string Text, int At) best = (0, "", "", 0);
        foreach (var (name, raw, weight) in r.Fields)
        {
            if (string.IsNullOrWhiteSpace(raw) || raw == r.Title || name.Length == 0) continue;
            var text = Texts.Tidy(raw);
            var hits = new HashSet<Question.Part>();
            var at = -1;
            for (var i = 0; i < text.Length;)
            {
                if (!char.IsLetterOrDigit(text[i])) { i++; continue; }
                var from = i;
                while (i < text.Length && char.IsLetterOrDigit(text[i])) i++;
                var word = new Word(text[from..i].ToLowerInvariant());
                foreach (var q in asked) if (q.Fits(word, weight >= Name)) { hits.Add(q); if (at < 0) at = from; }
            }
            if (hits.Count > best.Hits) best = (hits.Count, name, text, at);
        }
        if (best.Hits == 0) return null;
        var start = best.At <= 40 ? 0 : best.Text.IndexOf(' ', best.At - 40) + 1;
        var end = best.Text.Length <= start + 140 ? best.Text.Length : best.Text.LastIndexOf(' ', start + 140);
        if (end <= start) end = Math.Min(best.Text.Length, start + 140);
        return $"{best.Name}: {(start > 0 ? "… " : "")}{string.Join(' ', best.Text[start..end].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))}{(end < best.Text.Length ? " …" : "")}";
    }
}
