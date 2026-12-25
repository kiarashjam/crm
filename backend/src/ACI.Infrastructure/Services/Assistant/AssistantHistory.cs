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
    private const int MaxLetters = 100;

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
        var asked = await ReadAsync(query, userId, organizationId, ct);
        if (asked.IsFailure) return asked.Error;
        var (who, from, to, skip, take, page) = asked.Value;
        if (Unknown("type", query.Types, ActivityService.ValidActivityTypes) is { } noType) return noType;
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
        if (!string.IsNullOrWhiteSpace(query.Words))
        {
            if (types.Any(t => LookKinds.OfActivity(t) == null)) return DomainErrors.AssistantFind.Invalid("The updates that the app writes itself (system) are not searched by words.");
            foreach (var word in await _search.EachWordAsync(query.Words, [LookKinds.Note, LookKinds.Call, LookKinds.Email, LookKinds.Meeting], userId, organizationId, ct: ct))
                entries = entries.Where(a => word.In.Contains(a.Id));
        }
        return new LookListDto<LookHistoryDto>(await entries.CountAsync(ct), page, await entries.ReadAsync(_db, organizationId, skip, take, sales, null, ct))
        {
            DirectionNotKnown = query.Direction == null ? null : await entries.CountAsync(a => a.Direction == null, ct),
        };
    }

    public async Task<Result<LookListDto<LookChangeDto>>> ChangesAsync(LookChangesQuery query, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var sales = await _modules.IsOnAsync(organizationId, WorkspaceModules.Sales, ct);
        var asked = await ReadAsync(query, userId, organizationId, ct);
        if (asked.IsFailure) return asked.Error;
        var (who, from, to, skip, take, page) = asked.Value;

        var kinds = WithHistory.Where(k => sales || k is not (LookKinds.Lead or LookKinds.Deal)).ToList();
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
        // Whoever asks about a name means the record, whatever it is called by now, and one that is gone is known by its name alone.
        if (!string.IsNullOrWhiteSpace(query.Words))
            foreach (var word in await _search.EachWordAsync(query.Words, kinds, userId, organizationId, inNames: true, ct))
                lines = lines.Where(e => (e.EntityId != null && word.In.Contains(e.EntityId.Value)) || e.EntityLabel!.Contains(word.Word) || e.Summary.Contains(word.Word) || e.ActorName!.Contains(word.Word));
        if (who != null) lines = lines.Where(e => e.ActorUserId == who);
        if (from != null) lines = lines.Where(e => e.CreatedAtUtc >= from);
        if (to != null) lines = lines.Where(e => e.CreatedAtUtc < to);
        var rows = await lines.OrderByDescending(e => e.CreatedAtUtc).ThenBy(e => e.Id).Skip(skip).Take(take).ToListAsync(ct);
        return new LookListDto<LookChangeDto>(await lines.CountAsync(ct), page, rows.Select(e => new LookChangeDto(
            LookText.Utc(e.CreatedAtUtc), e.ActorName, e.Action, e.EntityType, e.EntityId, e.EntityLabel, e.Summary,
            // What somebody outside typed as a lead's message is on the lead, marked as theirs.
            AuditChanges.Read(e.Changes).Where(c => c.Field != "description").ToList())).ToList());
    }

    private sealed record Asked(Guid? Who, DateTime? From, DateTime? To, int Skip, int Take, int Page);

    /// <summary>The filters both lists have, or what is wrong with one of them.</summary>
    private async Task<Result<Asked>> ReadAsync(LookChangesQuery query, Guid userId, Guid organizationId, CancellationToken ct)
    {
        Guid? who = null;
        if (query.Who != null)
        {
            var people = await _workspace.PeopleAsync(organizationId, ct);
            who = query.Who == "me" ? userId : Guid.TryParse(query.Who, out var id) && people.Any(p => p.Id == id) ? id : null;
            if (who == null) return DomainErrors.AssistantFind.UnknownChoice("colleague", query.Who, people.Select(p => p.Name));
        }
        if (query.Words?.Length > MaxLetters) return DomainErrors.AssistantFind.Invalid($"Say in at most {MaxLetters} letters what to look for.");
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
