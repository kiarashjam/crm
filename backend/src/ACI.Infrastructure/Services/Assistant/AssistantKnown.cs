using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Infrastructure.Persistence;
using Assistant.Search;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantKnown"/>
/// <remarks>Each table is read once, a few narrow columns of it, however long the list is.</remarks>
public sealed class AssistantKnown : IAssistantKnown
{
    private const int MostPeople = 500;
    private const int MostEach = 10;
    private const string ByEmail = "email", ByPhone = "phone", ByName = "name";
    private static readonly string[] Surest = [ByEmail, ByPhone, ByName];
    private static readonly string[] Kinds = [LookKinds.Member, LookKinds.Contact, LookKinds.Lead, LookKinds.Company];

    /// <summary>What stands behind a company's name for the law, and is often left out: "Hôtel du Lac SA" is "Hôtel du Lac". "S.à r.l." is read as "sa rl".</summary>
    private static readonly HashSet<string> LegalForms = ["sa", "ag", "gmbh", "sarl", "rl", "sas", "srl", "spa", "ltd", "limited", "llc", "inc", "corp", "plc", "kg", "ohg", "se", "bv", "nv"];

    /// <summary>And for the family or the partners: "Weinhandlung Keller &amp; Söhne" can be what a bill calls "Weinhandlung Keller".</summary>
    private static readonly HashSet<string> AndOthers = ["et", "und", "and", "sohn", "sohne", "fils", "sons", "cie", "co", "freres", "partner", "partners", "associes"];

    private readonly AppDbContext _db;
    private readonly IWorkspaceModules _modules;

    public AssistantKnown(AppDbContext db, IWorkspaceModules modules)
    {
        _db = db;
        _modules = modules;
    }

    private sealed record Somebody(LookMatchDto Shown, string?[] Emails, string?[] Phones, string?[] Names);

    public async Task<Result<LookKnownDto>> KnownAsync(LookKnownQuery query, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var people = query.People ?? [];
        if (people.Count is 0 or > MostPeople || people.Any(p => p is null)) return DomainErrors.AssistantFind.Invalid($"Say in \"people\" whom to look for: 1 to {MostPeople}, each with a name, e-mails or phones.");
        if (query.Kinds?.FirstOrDefault(k => !Kinds.Contains(k)) is { } unknown) return DomainErrors.AssistantFind.UnknownChoice("kind", unknown, Kinds);
        var there = LookKinds.In(await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct), await _modules.IsOnAsync(organizationId, WorkspaceModules.Club, ct));
        var looked = Kinds.Where(k => there.Contains(k) && (query.Kinds is not { Count: > 0 } || query.Kinds.Contains(k))).ToList();

        var towns = !looked.Contains(LookKinds.Company) ? [] : (await _db.Companies.AsNoTracking().Where(c => c.OrganizationId == organizationId && c.Location != null).Select(c => c.Location!).Distinct().ToListAsync(ct)).Select(WordsOf).Where(t => t.Length > 0).ToList();
        string? NameKey(string? name, bool company) => company ? CompanyKey(name, towns) : KeyOf(WordsOf(name));
        var here = await ReadAsync(looked, userId, organizationId, ct);
        ILookup<string, Somebody> By(Func<Somebody, IEnumerable<string?>> keys) =>
            here.SelectMany(h => keys(h).OfType<string>().Distinct().Select(key => (key, h))).ToLookup(k => k.key, k => k.h);
        var (emails, phones, names) = (By(h => h.Emails.Select(MatchKeys.Email)), By(h => h.Phones.Select(MatchKeys.Phone)),
            By(h => h.Names.Select(n => NameKey(n, h.Shown.Kind == LookKinds.Company))));

        IReadOnlyList<LookMatchDto> KnownAs(LookSomebodyDto one) =>
            (one.Emails ?? []).Select(MatchKeys.Email).OfType<string>().SelectMany(e => emails[e]).Select(h => (h, by: ByEmail))
            .Concat((one.Phones ?? []).Select(MatchKeys.Phone).OfType<string>().SelectMany(p => phones[p]).Select(h => (h, by: ByPhone)))
            .Concat(new[] { false, true }.Select(company => (company, key: NameKey(one.Name, company))).Where(n => n.key != null)
                .SelectMany(n => names[n.key!].Where(h => h.Shown.Kind == LookKinds.Company == n.company)).Select(h => (h, by: ByName)))
            .DistinctBy(k => (k.h.Shown.Kind, k.h.Shown.Id))
            .OrderBy(k => Array.IndexOf(Surest, k.by)).ThenBy(k => Array.IndexOf(Kinds, k.h.Shown.Kind))
            // First the company that is called just so, then those that only begin like it.
            .ThenBy(k => k.h.Shown.Kind == LookKinds.Company && MatchKeys.Fold(k.h.Shown.Title) != MatchKeys.Fold(one.Name)).ThenBy(k => k.h.Shown.Title, StringComparer.Ordinal)
            .Take(MostEach).Select(k => k.h.Shown with { By = k.by }).ToList();
        return new LookKnownDto(people.Select(KnownAs).ToList(), looked);
    }

    private async Task<List<Somebody>> ReadAsync(IReadOnlyCollection<string> kinds, Guid userId, Guid org, CancellationToken ct)
    {
        var here = new List<Somebody>();
        void Add(string kind, Guid id, string? title, string? detail, string? state, string?[] emails, string?[] phones, params string?[] names) =>
            here.Add(new Somebody(new LookMatchDto(kind, id, title ?? "", detail, state, ""), emails, phones, [title, .. names]));

        // The app keeps a contact for every lead. The two are one person, found by what stands on either: told as the lead while
        // it is one, and as the contact once it is a customer.
        var contacts = (await _db.Contacts.AsNoTracking().Where(c => c.OrganizationId == org && !c.IsArchived)
            .Select(c => new { c.Id, c.Name, c.Email, c.Phone, c.JobTitle, Company = c.Company!.Name, c.DoNotContact }).ToListAsync(ct)).ToDictionary(c => c.Id);
        var leads = !kinds.Contains(LookKinds.Lead) ? [] : await _db.Leads.AsNoTracking().Where(l => l.OrganizationId == org)
            .Select(l => new { l.Id, l.Name, l.Email, l.Phone, l.ContactPersonName, l.ContactPersonEmail, l.ContactPersonPhone, Company = l.Company!.Name, l.Status, l.IsConverted, l.ConvertedToContactId }).ToListAsync(ct);
        if (kinds.Contains(LookKinds.Contact))
        {
            var theirs = leads.ToLookup(l => l.ConvertedToContactId);
            foreach (var c in contacts.Values.Where(c => !theirs.Contains(c.Id) || theirs[c.Id].Any(l => l.IsConverted)))
            {
                var were = theirs[c.Id].Where(l => l.IsConverted).ToList();
                Add(LookKinds.Contact, c.Id, c.Name, LookText.Join(", ", c.JobTitle, c.Company), c.DoNotContact ? "do not contact" : null,
                    [c.Email, .. were.Select(l => l.Email)], [c.Phone, .. were.Select(l => l.Phone)], [.. were.Select(l => l.Name)]);
            }
        }
        foreach (var l in leads)
        {
            var them = l.ConvertedToContactId is Guid id ? contacts.GetValueOrDefault(id) : null;
            if (l.IsConverted && them != null && kinds.Contains(LookKinds.Contact)) continue;
            Add(LookKinds.Lead, l.Id, l.Name, l.Company, LookText.Join(", ", l.Status, them?.DoNotContact == true ? "do not contact" : null),
                [l.Email, l.ContactPersonEmail, them?.Email], [l.Phone, l.ContactPersonPhone, them?.Phone], l.ContactPersonName, them?.Name);
        }
        if (kinds.Contains(LookKinds.Member))
            foreach (var m in await _db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == org && m.ErasedAtUtc == null)
                .Select(m => new { m.Id, m.FirstName, m.LastName, m.Email, m.Phone, m.Tier, m.Status }).ToListAsync(ct))
                Add(LookKinds.Member, m.Id, LookText.Join(" ", m.FirstName, m.LastName), m.Tier, LookText.Words(m.Status), [m.Email], [m.Phone]);
        if (kinds.Contains(LookKinds.Company))
        {
            // Whether a supplier is a client too is asked of its deals.
            var deals = await _modules.IsOnAsync(org, WorkspaceModules.Sales, ct) ? await CompanyDeals.OfAsync(_db, null, userId, org, ct) : null;
            foreach (var c in await _db.Companies.AsNoTracking().Where(c => c.OrganizationId == org).Select(c => new { c.Id, c.Name, c.Location, c.Industry }).ToListAsync(ct))
                Add(LookKinds.Company, c.Id, c.Name, LookText.Join(", ", c.Location, c.Industry, deals?.Invoke(c.Id).InWords()), null, [], []);
        }
        return here;
    }

    /// <summary>The words of a name as the search compares them: "Zoë" is "ZOE", and "Mueller" is "Müller".</summary>
    private static string[] WordsOf(string? name) => LookWords.Compared(name?.Replace(".", ""));

    /// <summary>In one order: "Zoë Martin" and "Martin Zoë" are one.</summary>
    private static string? KeyOf(string[] words) => words.Length == 0 ? null : string.Join(' ', words.Order(StringComparer.Ordinal));

    /// <summary>
    /// What of a company's name is its own: not its legal form, nor "&amp; Söhne", nor the town behind it, as far as anything is
    /// left that could be a name. Those that are the same then are told as similar, never as one.
    /// </summary>
    private static string? CompanyKey(string? name, IReadOnlyCollection<string[]> towns)
    {
        var words = WordsOf(name);
        foreach (var left in new[] { LegalForms, AndOthers })
            if (words.Where(w => !left.Contains(w)).ToArray() is { Length: > 0 } own) words = own;
        if (towns.FirstOrDefault(t => words.Length - t.Length >= 2 && words.AsSpan(words.Length - t.Length).SequenceEqual(t)) is { } town) words = words[..^town.Length];
        return KeyOf(words);
    }
}
