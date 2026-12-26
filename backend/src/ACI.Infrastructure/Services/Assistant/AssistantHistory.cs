using System.Globalization;
using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantHistory"/>
public sealed class AssistantHistory : IAssistantHistory
{
    /// <summary>What the history is told of. All but a task have a timeline too.</summary>
    private static readonly string[] WithHistory = [LookKinds.Lead, LookKinds.Deal, LookKinds.Contact, LookKinds.Company, LookKinds.Task];

    private readonly AppDbContext _db;
    private readonly IWorkspaceModules _modules;
    private readonly IWorkspaceRecords _records;
    private readonly IAssistantWorkspace _workspace;
    private readonly IAssistantSearch _search;

    public AssistantHistory(AppDbContext db, IWorkspaceModules modules, IWorkspaceRecords records, IAssistantWorkspace workspace, IAssistantSearch search)
    {
        _db = db;
        _modules = modules;
        _records = records;
        _workspace = workspace;
        _search = search;
    }

    public async Task<Result<LookListDto<LookHistoryDto>>> ActivityAsync(LookActivityQuery query, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var sales = await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct);
        var asked = await ReadAsync(query, sales, userId, organizationId, ct);
        if (asked.IsFailure) return asked.Error;
        var (who, from, to, skip, take, page) = asked.Value;
        if (Unknown("type", query.Types, ActivityService.ValidActivityTypes) is { } noType) return noType;
        if (query.Of != null) return DomainErrors.AssistantFind.Invalid("\"of\" is for the changes. This list is asked by \"types\".");
        if (Unknown("direction", query.Direction == null ? null : [query.Direction], ActivityFacts.Directions) is { } noDirection) return noDirection;

        var entries = _db.TimelineOf(userId, organizationId);
        if (query.Record is { } record)
        {
            var kinds = WithHistory.Where(k => k != LookKinds.Task && (sales || k is not (LookKinds.Lead or LookKinds.Deal))).ToList();
            if (await UnknownRecordAsync(record, kinds, userId, organizationId, ct) is { } noRecord) return noRecord;
            entries = entries.Where(await _db.EntriesOnAsync(record.Kind!, record.Id, organizationId, ct));
        }
        var types = query.Types is { Count: > 0 } ? query.Types : ActivityService.ValidActivityTypes.Where(t => LookKinds.OfActivity(t) != null).ToList();
        entries = entries.Where(a => types.Contains(a.Type));
        if (from != null) entries = entries.Where(a => a.OccurredAtUtc >= from);
        if (to != null) entries = entries.Where(a => a.OccurredAtUtc < to);
        // Left out, an e-mail that nobody gave a direction would read as "nobody wrote": it is in both, and says that it is not known.
        if (query.Direction != null) entries = entries.Where(a => a.Direction == query.Direction || (a.Direction == null && (a.Type == "email" || a.Type == "call")));
        // A customer's answer is kept under the colleague they answered: that is whose answers it is, not what the colleague did.
        if (who != null) entries = entries.Where(a => a.UserId == who && (query.Direction == ActivityFacts.Inbound || a.Type != "email" || a.Direction != ActivityFacts.Inbound));
        if (query.Words?.Any(w => !string.IsNullOrWhiteSpace(w)) == true && types.Any(t => LookKinds.OfActivity(t) == null)) return DomainErrors.AssistantFind.Invalid("The updates that the app writes itself (system) are not searched by words.");
        var wordings = await EachAsync(query, [LookKinds.Note, LookKinds.Call, LookKinds.Email, LookKinds.Meeting], inNames: false, userId, organizationId, ct);
        if (wordings.Count > 0)
        {
            var fitting = wordings.SelectMany(words => words.Select(w => w.In).Aggregate((all, one) => all.Intersect(one).ToList())).Distinct().ToList();
            entries = entries.Where(a => fitting.Contains(a.Id));
        }
        var notKnown = query.Direction == null ? null : (int?)await entries.CountAsync(a => a.Direction == null, ct);
        if (query.PerPerson != true)
            return new LookListDto<LookHistoryDto>(await entries.CountAsync(ct), page, await entries.ReadAsync(_db, organizationId, skip, take, sales, null, ct)) { DirectionNotKnown = notKnown };

        // A lead and the contact it became are one person.
        var each = await entries.Select(a => new { a.Id, a.OccurredAtUtc, a.CreatedAtUtc, Person = a.ContactId ?? a.Lead!.ConvertedToContactId ?? a.LeadId ?? a.Deal!.ContactId ?? a.DealId }).ToListAsync(ct);
        var people = each.OrderByDescending(a => a.OccurredAtUtc).ThenByDescending(a => a.CreatedAtUtc).ThenBy(a => a.Id).GroupBy(a => a.Person ?? a.Id).Select(p => (Newest: p.First().Id, Entries: p.Count())).ToList();
        var shown = people.Skip(skip).Take(take).ToList();
        var newest = shown.Select(p => p.Newest).ToList();
        var items = await entries.Where(a => newest.Contains(a.Id)).ReadAsync(_db, organizationId, 0, take, sales, null, ct);
        return new LookListDto<LookHistoryDto>(people.Count, page, items.Zip(shown, (item, person) => item with { Entries = person.Entries }).ToList()) { DirectionNotKnown = notKnown, Entries = each.Count };
    }

    public async Task<Result<LookListDto<LookChangeDto>>> ChangesAsync(LookChangesQuery query, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var sales = await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct);
        var asked = await ReadAsync(query, sales, userId, organizationId, ct);
        if (asked.IsFailure) return asked.Error;
        var (who, from, to, skip, take, page) = asked.Value;

        var kinds = WithHistory.Where(k => sales || k is not (LookKinds.Lead or LookKinds.Deal)).ToList();
        if (query.Of is { } of)
        {
            if (Unknown("kind", [of], kinds) is { } noSuchKind) return noSuchKind;
            kinds = [of];
        }
        var deals = _db.Deals.VisibleTo(_db, userId, organizationId);
        var tasks = _db.TaskItems.VisibleTo(_db, userId, organizationId);
        var seesAll = await _db.OrganizationMembers.Where(m => m.OrganizationId == organizationId && m.UserId == userId).AnyAsync(DealVisibility.SeesAllDeals, ct);
        // Nothing says any more whether a deleted deal was a private one, or a deleted task was on
        // one: its history stays with whoever made it and who may see every deal.
        var lines = _db.AuditEvents.AsNoTracking().Where(e => e.OrganizationId == organizationId && kinds.Contains(e.EntityType)
            && (seesAll
                || (e.EntityType != LookKinds.Deal && e.EntityType != LookKinds.Task)
                || (e.EntityType == LookKinds.Deal && (deals.Any(d => d.Id == e.EntityId) || (e.OwnerUserId == userId && !_db.Deals.Any(d => d.Id == e.EntityId))))
                || (e.EntityType == LookKinds.Task && (tasks.Any(t => t.Id == e.EntityId) || (e.OwnerUserId == userId && !_db.TaskItems.Any(t => t.Id == e.EntityId))))));
        if (query.Record is { } record)
        {
            if (Unknown("kind", [record.Kind ?? ""], kinds) is { } noKind) return noKind;
            lines = lines.Where(e => e.EntityType == record.Kind && e.EntityId == record.Id);
            if (!await lines.AnyAsync(ct) && await UnknownRecordAsync(record, kinds, userId, organizationId, ct) is { } noRecord) return noRecord;
        }
        if (who != null) lines = lines.Where(e => e.ActorUserId == who);
        if (from != null) lines = lines.Where(e => e.CreatedAtUtc >= from);
        if (to != null) lines = lines.Where(e => e.CreatedAtUtc < to);
        // The app makes a contact with every new lead: told of both, it reads like two people.
        var all = lines;
        var twice = all.Where(e => e.EntityType == LookKinds.Contact && e.Action == "created").SelectMany(e => all.Where(l => l.EntityType == LookKinds.Lead && l.Action == "created" && l.ActorUserId == e.ActorUserId
            && l.CreatedAtUtc > e.CreatedAtUtc.AddMinutes(-1) && l.CreatedAtUtc < e.CreatedAtUtc.AddMinutes(1) && _db.Contacts.Any(c => c.Id == e.EntityId && c.ConvertedFromLeadId == l.EntityId)), (e, l) => new { e.Id, Lead = l.Id });
        // Whoever asks about a name means the record, whatever it is called by now, and one that is gone is known by its name alone.
        var wordings = await EachAsync(query, kinds, inNames: true, userId, organizationId, ct);
        if (wordings.Count > 0)
        {
            var fitting = new HashSet<Guid>();
            foreach (var words in wordings)
            {
                var each = new List<HashSet<Guid>>();
                foreach (var word in words)
                {
                    // One after the other: with both in one condition SQL Server goes through the whole list of records again for every line.
                    var (ofThem, told) = (lines.Where(e => e.EntityId != null && word.In.Contains(e.EntityId.Value)), lines.Where(e => e.EntityLabel!.Contains(word.Word) || e.Summary.Contains(word.Word) || e.ActorName!.Contains(word.Word)));
                    each.Add([.. await ofThem.Select(e => e.Id).ToListAsync(ct), .. await told.Select(e => e.Id).ToListAsync(ct)]);
                }
                fitting.UnionWith(each.Aggregate<IEnumerable<Guid>>((all, one) => all.Intersect(one)));
            }
            var fit = fitting.ToList();
            var ids = fit.Except(await twice.Where(t => fit.Contains(t.Id) && fit.Contains(t.Lead)).Select(t => t.Id).ToListAsync(ct)).ToList();
            lines = lines.Where(e => ids.Contains(e.Id));
        }
        else lines = lines.Where(e => !twice.Any(t => t.Id == e.Id));

        var saves = lines.GroupBy(e => new { e.EntityId, e.EntityType, e.ActorUserId, e.CreatedAtUtc.Date, e.CreatedAtUtc.Hour, e.CreatedAtUtc.Minute }).Select(g => new { g.Key, Last = g.Max(e => e.CreatedAtUtc), Saves = 1 })
            .OrderByDescending(s => s.Last).ThenBy(s => s.Key.EntityId).ThenBy(s => s.Key.ActorUserId);
        var (total, entries) = (await saves.CountAsync(ct), (int?)null);
        var shown = await (query.PerPerson == true ? saves : saves.Skip(skip).Take(take)).ToListAsync(ct);
        if (query.PerPerson == true)
        {
            // A lead and the contact it became are one person.
            var contacts = await _db.Leads.Where(l => l.OrganizationId == organizationId && l.ConvertedToContactId != null).Select(l => new { l.Id, l.ConvertedToContactId }).ToDictionaryAsync(l => l.Id, l => l.ConvertedToContactId, ct);
            var each = shown.GroupBy(s => s.Key.EntityId is { } id ? contacts.GetValueOrDefault(id) ?? id : Guid.NewGuid()).Select(p => new { p.First().Key, p.First().Last, Saves = p.Count() }).ToList();
            (total, entries, shown) = (each.Count, total, each.Skip(skip).Take(take).ToList());
        }
        if (shown.Count == 0) return new LookListDto<LookChangeDto>(total, page, []) { Entries = entries };

        var (oldest, latest, records) = (shown.Min(s => s.Last).AddMinutes(-1), shown.Max(s => s.Last), shown.Select(s => s.Key.EntityId).Distinct().ToList());
        var rows = (await lines.Where(e => e.CreatedAtUtc > oldest && e.CreatedAtUtc <= latest && records.Contains(e.EntityId)).ToListAsync(ct))
            .ToLookup(e => new { e.EntityId, e.EntityType, e.ActorUserId, e.CreatedAtUtc.Date, e.CreatedAtUtc.Hour, e.CreatedAtUtc.Minute });
        return new LookListDto<LookChangeDto>(total, page, shown.Select(s =>
        {
            var saved = rows[s.Key].OrderBy(e => e.CreatedAtUtc).ThenBy(e => e.Id).ToList();
            var (first, last) = (saved[0], saved[^1]);
            return new LookChangeDto(LookText.Utc(s.Last), last.ActorName, first.Action, last.EntityType, last.EntityId, last.EntityLabel, string.Join("; ", saved.Select(e => e.Summary).Distinct()),
                // What somebody outside typed as a lead's message is on the lead, marked as theirs.
                saved.SelectMany(e => AuditChanges.Read(e.Changes)).Where(c => c.Field != "description").Distinct().Select(LeadTracker.InWords).ToList()) { Entries = query.PerPerson == true ? s.Saves : null };
        }).ToList()) { Entries = entries };
    }

    /// <summary>Of each wording the words that say something, with what has them.</summary>
    private async Task<List<IReadOnlyList<LookWordDto>>> EachAsync(LookChangesQuery query, IReadOnlyList<string> kinds, bool inNames, Guid userId, Guid organizationId, CancellationToken ct)
    {
        var wordings = new List<IReadOnlyList<LookWordDto>>();
        foreach (var wording in query.Words ?? [])
            if (await _search.EachWordAsync(wording, kinds, userId, organizationId, inNames, ct) is { Count: > 0 } words) wordings.Add(words);
        return wordings;
    }

    private sealed record Asked(Guid? Who, DateTime? From, DateTime? To, int Skip, int Take, int Page);

    /// <summary>The filters both lists have, or what is wrong with one of them.</summary>
    private async Task<Result<Asked>> ReadAsync(LookChangesQuery query, bool sales, Guid userId, Guid organizationId, CancellationToken ct)
    {
        // Said first, as everywhere in the app. Of all that has a history only these two belong to a module.
        if (!sales && (query.Of is LookKinds.Lead or LookKinds.Deal || query.Record?.Kind is LookKinds.Lead or LookKinds.Deal)) return DomainErrors.Modules.Off(WorkspaceModules.Sales);
        Guid? who = null;
        if (query.Who != null)
        {
            var people = await _workspace.PeopleAsync(organizationId, ct);
            who = query.Who == "me" ? userId : Guid.TryParse(query.Who, out var id) && people.Any(p => p.Id == id) ? id : null;
            if (who == null) return DomainErrors.AssistantFind.UnknownChoice("colleague", query.Who, people.Select(p => p.Name));
        }
        if (query.Words?.Count > LookWords.MaxWordings || query.Words?.Any(w => w.Length > LookWords.MaxLetters) == true)
            return DomainErrors.AssistantFind.Invalid($"Say it in at most {LookWords.MaxWordings} ways, each of at most {LookWords.MaxLetters} letters.");
        var zone = await _workspace.ZoneAsync(organizationId, ct);
        if (!TryMoment(query.From, zone, 0, out var from) || !TryMoment(query.To, zone, 1, out var to))
            return DomainErrors.AssistantFind.Invalid("A day is written 2026-11-02, and a moment with its zone: 2026-11-02T14:00:00Z.");
        if (from >= to) return DomainErrors.AssistantFind.Invalid("The period ends before it starts.");
        var (take, page) = (Math.Clamp(query.Take ?? 20, 1, 100), Math.Clamp(query.Page ?? 1, 1, 1_000_000));
        return new Asked(who, from, to, (page - 1) * take, take, page);
    }

    /// <param name="daysOn">1 for the end of a period: its last day counts whole.</param>
    private static bool TryMoment(string? text, TimeZoneInfo zone, int daysOn, out DateTime? utc)
    {
        utc = null;
        if (text == null) return true;
        if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
        {
            if (day.Year is < 1900 or > 2200) return false;
            utc = RegionalSettings.StartOfDayUtc(day.AddDays(daysOn), zone);
            return true;
        }
        if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at) || at.Kind == DateTimeKind.Unspecified) return false;
        utc = at.ToUniversalTime();
        return true;
    }

    private static Error? Unknown(string what, IReadOnlyList<string>? asked, IReadOnlyCollection<string> known) =>
        asked?.FirstOrDefault(a => !known.Contains(a)) is { } no ? DomainErrors.AssistantFind.UnknownChoice(what, no, known) : null;

    private async Task<Error?> UnknownRecordAsync(LookRecordRef record, IReadOnlyCollection<string> kinds, Guid userId, Guid organizationId, CancellationToken ct)
    {
        if (Unknown("kind", [record.Kind ?? ""], kinds) is { } noKind) return noKind;
        var there = record.Kind == LookKinds.Task
            ? await _db.TaskItems.VisibleTo(_db, userId, organizationId).AnyAsync(t => t.Id == record.Id, ct)
            : await _records.ExistsAsync(record.Kind!, record.Id, userId, organizationId, ct);
        return there ? null : DomainErrors.AssistantFind.NotFound;
    }
}
