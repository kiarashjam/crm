using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>
/// What the team last had to do with somebody, as far as it was put down: whether a person was contacted is told by this, and
/// not by a status that somebody picked. What they wrote themselves, and the last note about them, stand beside it.
/// </summary>
/// <param name="At">When the team last spoke to them, met them, wrote to them or tried to, or sent them a contract; null when nothing of it was put down.</param>
/// <param name="What">What that was, what came of it, and who put it down.</param>
/// <param name="They">When they last wrote or signed, or called and nobody took it.</param>
/// <param name="Note">The last note about them, whose it is and what stands over it.</param>
/// <param name="Written">The last entry of any kind that has words in it (<see cref="LastTalks.WordsAsync"/>).</param>
internal sealed record LastTalk(DateTime? At, string? What = null, (DateTime At, string How)? They = null, (DateTime At, (string By, string? Title) Is)? Note = null, (DateTime At, Guid Entry)? Written = null)
{
    public static readonly LastTalk None = new((DateTime?)null);

    /// <summary>When somebody last had them on the line or met them, and not only wrote to them or tried to reach them.</summary>
    public DateTime? Spoke { get; init; }

    /// <summary>When the team last reached them, by e-mail too: a call that nobody took reaches nobody.</summary>
    public DateTime? Reached { get; init; }

    /// <summary>Whether somebody phoned and did not reach them.</summary>
    public bool Tried { get; init; }

    /// <summary>The same for two records that are one person to the team.</summary>
    public LastTalk And(LastTalk? other)
    {
        if (other == null) return this;
        var last = At == null || other.At > At ? other : this;
        return new(last.At, last.What, Later(They, other.They), Later(Note, other.Note), Later(Written, other.Written)) { Spoke = Later(Spoke, other.Spoke), Reached = Later(Reached, other.Reached), Tried = Tried || other.Tried };
    }

    private static DateTime? Later(DateTime? one, DateTime? another) => one == null || another > one ? another : one;

    private static (DateTime At, T)? Later<T>((DateTime At, T)? one, (DateTime At, T)? another) => one == null || another?.At > one.Value.At ? another : one;

    /// <summary>In words. What they wrote and a note are said when they are newer: "never" beside a note of yesterday would be taken for "nobody knows them".</summary>
    /// <param name="inFull">With what stands over the note, because many a call is only written down in one. A hit of the search leaves it out: it would look like words that were found.</param>
    public string In(TimeZoneInfo zone, bool inFull = true) => LookText.Join("; ",
        At is DateTime at ? $"{LookText.Day(at, zone)}, {What}" : "no call, meeting or e-mail written down",
        They is { } they && !(they.At < At) ? $"they {they.How} on {LookText.Day(they.At, zone)}" : null,
        Note is { } note && !(note.At < At) ? $"last note on {LookText.Day(note.At, zone)}, {note.Is.By}{(inFull ? $"{(note.Is.Title is { } title ? $": \"{title}\"" : null)}, which may tell of a call or a visit" : null)}" : null)!;
}

/// <summary>Reads the <see cref="LastTalk"/> of records. Each that was asked for is in the answer.</summary>
/// <remarks>
/// It counts what the team did: a call, also one that nobody took, a meeting that took place, an e-mail that a colleague wrote,
/// a contract that went out, and the days of the tracker. A lead, the contact it became and their deal are one person to the team, so a call on the one
/// is not missing on the other. An entry on somebody else's private deal is left out.
/// </remarks>
internal static class LastTalks
{
    private const int FirstWords = 240, OfATitle = 60, Few = 100;

    private static readonly string[] Types = ["call", "meeting", "video", "demo", "email", "note"], CameToNothing = ["no_show", "cancelled", "rescheduled"];

    /// <summary>With each of these leads, and with the contact it became.</summary>
    public static async Task<IReadOnlyDictionary<Guid, LastTalk>> OfLeadsAsync(AppDbContext db, IReadOnlyCollection<Guid> leads, Guid userId, Guid organizationId, TimeZoneInfo zone, CancellationToken ct)
    {
        if (leads.Count == 0) return new Dictionary<Guid, LastTalk>();
        var became = await db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && leads.Contains(l.Id) && l.ConvertedToContactId != null)
            .ToDictionaryAsync(l => l.Id, l => l.ConvertedToContactId!.Value, ct);
        var contacts = await OfContactsAsync(db, became.Values.Distinct().ToList(), userId, organizationId, zone, ct);
        var on = await OnAsync(db, leads, userId, organizationId, zone, ct);
        return on.ToDictionary(l => l.Key, l => l.Value.And(became.TryGetValue(l.Key, out var contact) ? contacts[contact] : null));
    }

    /// <summary>With each of these contacts, before they were one as well, and on their deals.</summary>
    public static async Task<IReadOnlyDictionary<Guid, LastTalk>> OfContactsAsync(AppDbContext db, IReadOnlyCollection<Guid> contacts, Guid userId, Guid organizationId, TimeZoneInfo zone, CancellationToken ct)
    {
        if (contacts.Count == 0) return new Dictionary<Guid, LastTalk>();
        var deals = await These(db.Deals.AsNoTracking().Where(d => d.OrganizationId == organizationId && d.ContactId != null), contacts, d => contacts.Contains(d.ContactId!.Value)).Select(d => new Part(d.ContactId!.Value, d.Id)).ToListAsync(ct);
        return await TogetherAsync(db, contacts, [.. await PartsAsync(db, contacts, organizationId, ct), .. deals], userId, organizationId, zone, ct);
    }

    private static async Task<List<Part>> PartsAsync(AppDbContext db, IReadOnlyCollection<Guid> contacts, Guid organizationId, CancellationToken ct) =>
        [.. contacts.Select(c => new Part(c, c)), .. await These(db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && l.ConvertedToContactId != null), contacts, l => contacts.Contains(l.ConvertedToContactId!.Value))
            .Select(l => new Part(l.ConvertedToContactId!.Value, l.Id)).ToListAsync(ct)];

    /// <summary>
    /// The rows of these ids, or every row when there are many of them: SQL Server goes through the whole list again for each
    /// row, so that it is quicker to read them all. What is too much is of nobody who was asked for.
    /// </summary>
    private static IQueryable<T> These<T>(IQueryable<T> rows, IReadOnlyCollection<Guid> ids, Expression<Func<T, bool>> areOf) => ids.Count > Few ? rows : rows.Where(areOf);

    /// <summary>On each of these deals, with its contact, or with the lead it came from; not what was said about another deal of theirs.</summary>
    public static async Task<IReadOnlyDictionary<Guid, LastTalk>> OfDealsAsync(AppDbContext db, IReadOnlyCollection<Guid> deals, Guid userId, Guid organizationId, TimeZoneInfo zone, CancellationToken ct)
    {
        if (deals.Count == 0) return new Dictionary<Guid, LastTalk>();
        var with = await db.Deals.AsNoTracking().Where(d => deals.Contains(d.Id) && d.ContactId != null).ToDictionaryAsync(d => d.Id, d => d.ContactId!.Value, ct);
        var leads = await db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && l.ConvertedToDealId != null && deals.Contains(l.ConvertedToDealId.Value))
            .Select(l => new Part(l.ConvertedToDealId!.Value, l.Id)).ToListAsync(ct);
        var theirs = (await PartsAsync(db, with.Values.Distinct().ToList(), organizationId, ct)).ToLookup(p => p.Of, p => p.Id);
        return await TogetherAsync(db, deals, [.. deals.Select(d => new Part(d, d)), .. leads, .. with.SelectMany(d => theirs[d.Value].Select(id => new Part(d.Key, id)))], userId, organizationId, zone, ct);
    }

    /// <summary>With anybody of each of these companies, or on a deal with it.</summary>
    public static async Task<IReadOnlyDictionary<Guid, LastTalk>> OfCompaniesAsync(AppDbContext db, IReadOnlyCollection<Guid> companies, Guid userId, Guid organizationId, TimeZoneInfo zone, CancellationToken ct)
    {
        if (companies.Count == 0) return new Dictionary<Guid, LastTalk>();
        var parts = new List<Part>();
        parts.AddRange(await db.Contacts.AsNoTracking().Where(c => c.OrganizationId == organizationId && c.CompanyId != null && companies.Contains(c.CompanyId.Value)).Select(c => new Part(c.CompanyId!.Value, c.Id)).ToListAsync(ct));
        parts.AddRange(await db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && l.CompanyId != null && companies.Contains(l.CompanyId.Value)).Select(l => new Part(l.CompanyId!.Value, l.Id)).ToListAsync(ct));
        parts.AddRange(await db.Deals.AsNoTracking().Where(d => d.OrganizationId == organizationId).Select(d => new { Company = d.CompanyId ?? d.Contact!.CompanyId, d.Id })
            .Where(d => d.Company != null && companies.Contains(d.Company.Value)).Select(d => new Part(d.Company!.Value, d.Id)).ToListAsync(ct));
        return await TogetherAsync(db, companies, parts, userId, organizationId, zone, ct);
    }

    /// <summary>The first words of what was last written about somebody, with its day and whose it is: ours, or what they wrote themselves.</summary>
    public static async Task<Func<LastTalk?, (string? Ours, AssistantTheirWords? Theirs)>> WordsAsync(AppDbContext db, IEnumerable<LastTalk> talks, Guid organizationId, TimeZoneInfo zone, CancellationToken ct, int letters = FirstWords)
    {
        var ids = talks.Select(t => t.Written?.Entry).OfType<Guid>().Distinct().ToList();
        var entries = (await db.Activities.AsNoTracking().Where(a => ids.Contains(a.Id)).ReadAsync(db, organizationId, 0, ids.Count, sales: false, null, ct)).ToDictionary(e => e.Id!.Value);
        return talk =>
        {
            if (talk?.Written is not { } written || !entries.TryGetValue(written.Entry, out var entry)) return (null, null);
            var said = $"{LookText.Join(", ", LookText.Day(entry.When, zone), entry.What == "email" ? "e-mail" : entry.What, entry.Who)}: {LookText.Clip(entry.Text, letters)}";
            return entry.FromOutside ? (null, new(said)) : (said, null);
        };
    }

    /// <summary>
    /// What people put down of what was: an entry in the calendar for next week is nothing yet, neither is a meeting nobody
    /// confirmed, and an e-mail that a rule or a series sent is nobody's.
    /// </summary>
    public static IQueryable<Activity> WrittenDown(AppDbContext db, Guid userId, Guid organizationId)
    {
        var now = DateTime.UtcNow;
        return db.TimelineOf(userId, organizationId).Where(a => a.OccurredAtUtc <= now
            && !db.MeetingBookings.Any(m => m.Id == a.Id && m.Status != MeetingBookingStatuses.Booked)
            && !db.OutboundMessages.Any(m => m.ActivityId == a.Id && !m.CountsAsResponse));
    }

    /// <summary>A record that belongs to what was asked for, such as a lead to the contact it became.</summary>
    private sealed record Part(Guid Of, Guid Id);

    private static async Task<IReadOnlyDictionary<Guid, LastTalk>> TogetherAsync(
        AppDbContext db, IReadOnlyCollection<Guid> asked, IReadOnlyCollection<Part> parts, Guid userId, Guid organizationId, TimeZoneInfo zone, CancellationToken ct)
    {
        var on = await OnAsync(db, parts.Select(p => p.Id).Distinct().ToList(), userId, organizationId, zone, ct);
        var of = parts.ToLookup(p => p.Of, p => on[p.Id]);
        return asked.Distinct().ToDictionary(id => id, id => of[id].Aggregate(LastTalk.None, (last, part) => last.And(part)));
    }

    private sealed record Entry(Guid Id, Guid? LeadId, Guid? ContactId, Guid? DealId, string Type, string? Direction, string? Outcome, DateTime OccurredAtUtc, string Who, string? Title, bool HasWords);

    /// <summary>What stands on each of these records itself, whatever kind it is.</summary>
    private static async Task<Dictionary<Guid, LastTalk>> OnAsync(AppDbContext db, IReadOnlyCollection<Guid> records, Guid userId, Guid organizationId, TimeZoneInfo zone, CancellationToken ct)
    {
        var written = WrittenDown(db, userId, organizationId).Where(a => Types.Contains(a.Type));
        Task<List<Entry>> ReadAsync(Expression<Func<Activity, bool>> which) => written.Where(which)
            .Select(a => new Entry(a.Id, a.LeadId, a.ContactId, a.DealId, a.Type, a.Direction, a.Outcome, a.OccurredAtUtc, a.User.Name, a.Type == "note" ? a.Subject : null, (a.Body != null && a.Body != "") || (a.Subject != null && a.Subject != ""))).ToListAsync(ct);
        // One kind of record after the other, for the same reason.
        List<Entry> entries = records.Count > Few ? await ReadAsync(a => true) :
        [
            .. await ReadAsync(a => a.LeadId != null && records.Contains(a.LeadId.Value)),
            .. await ReadAsync(a => a.ContactId != null && records.Contains(a.ContactId.Value)),
            .. await ReadAsync(a => a.DealId != null && records.Contains(a.DealId.Value)),
        ];
        var on = entries.DistinctBy(e => e.Id).SelectMany(e =>
        {
            var talk = Of(e.Type, e.Direction, e.Outcome, e.OccurredAtUtc, e.Who, LookText.Clip(e.Title, OfATitle)) with { Written = e.HasWords ? (e.OccurredAtUtc, e.Id) : null };
            return new[] { e.LeadId, e.ContactId, e.DealId }.OfType<Guid>().Distinct().Select(id => (Id: id, e.Type, At: e.OccurredAtUtc, Talk: talk));
        }).ToLookup(e => e.Id);
        // A contract is as hidden as the private deal it belongs to.
        var deals = db.Deals.VisibleTo(db, userId, organizationId);
        var contracts = (await These(db.Contracts.AsNoTracking().Where(c => c.OrganizationId == organizationId && (c.SentAtUtc != null || c.ClientSignedAtUtc != null) && (c.DealId == null || deals.Any(d => d.Id == c.DealId))),
                records, c => (c.LeadId != null && records.Contains(c.LeadId.Value)) || (c.DealId != null && records.Contains(c.DealId.Value)))
            .Select(c => new
            {
                c.LeadId, c.DealId, Who = db.Users.Where(u => u.Id == (c.SentByUserId ?? c.CreatedByUserId)).Select(u => u.Name).FirstOrDefault(),
                Days = new ContractDays(c.LeadId, c.Status, c.CreatedAtUtc, c.SentAtUtc, c.FirstViewedAtUtc, c.ClientSignedAtUtc, c.CounterSignedAtUtc, c.UpdatedAtUtc),
            }).ToListAsync(ct))
            .SelectMany(c => new[] { c.LeadId, c.DealId }.OfType<Guid>().Select(id => (Id: id, c.Days,
                Talk: new LastTalk(c.Days.SentAtUtc, LookText.Join(", ", "contract sent", c.Who), c.Days.ClientSignedAtUtc is DateTime signed ? (signed, "signed our contract") : null)))).ToLookup(c => c.Id);
        var leads = await db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && records.Contains(l.Id) && (l.LastContactedAt != null || l.PipelineState != null))
            .Select(l => new { l.Id, l.LastContactedAt, l.PipelineState }).ToDictionaryAsync(l => l.Id, ct);
        var today = RegionalSettings.TodayIn(zone, DateTime.UtcNow);
        return records.Distinct().ToDictionary(id => id, id =>
        {
            var last = on[id].Select(e => e.Talk).Concat(contracts[id].Select(c => c.Talk)).Aggregate(LastTalk.None, (one, another) => one.And(another));
            if (!leads.TryGetValue(id, out var lead)) return last;
            LastTalk ByTracker(DateOnly day, string how) => new(RegionalSettings.StartOfDayUtc(day, zone), $"{how} (from the tracker)");
            if (LeadTracker.LastContact(lead.PipelineState, today) is { } said) { var talk = ByTracker(said.Day, said.How); last = last.And(said.Reached ? talk with { Spoke = talk.At, Reached = talk.At } : talk with { Tried = true }); }
            // Where a contract of CadenceE stands, its day is the right one: that of the tracker can be typed.
            if (LeadTracker.Contract(lead.PipelineState)?.Sent is DateOnly sent && sent <= today && ContractStand.Of(contracts[id].Select(c => c.Days), lead.PipelineState, zone)!.ByTracker) last = last.And(ByTracker(sent, "contract sent"));
            // The app moves this day with every entry of the team, also with a meeting nobody came to. Such an entry says itself what it was.
            return lead.LastContactedAt is DateTime noted && !on[id].Any(e => e.Type != "note" && (e.At - noted).Duration() <= ActivityFacts.ClockSkew) ? last.And(new(noted, "how is not known") { Spoke = noted, Reached = noted }) : last;
        });
    }

    /// <summary>What one entry says; nothing, for a meeting that did not take place.</summary>
    private static LastTalk Of(string type, string? direction, string? outcome, DateTime at, string who, string? title)
    {
        var (missed, writes) = (outcome switch
        {
            "no_answer" => "nobody answered",
            "left_voicemail" or "left_message" => "left a message",
            "busy" => "the line was busy",
            "wrong_number" => "the number was wrong",
            _ => null,
        }, type == "email");
        return type switch
        {
            "note" => new(null, Note: (at, (who, title))),
            _ when !ActivityFacts.IsOurResponse(type, direction, outcome) => new(null, They: (at, type == "call" ? "called" : "wrote")),
            _ when CameToNothing.Contains(outcome) => LastTalk.None,
            // Of an e-mail that nobody said it of, only who wrote it down is known: it may be theirs. The search says so in the same words.
            _ => new(at, LookText.Join(", ", writes ? "e-mail" : type, missed, writes && direction == null ? $"entered by {who}, direction not known" : who)) { Spoke = writes || missed != null ? null : at, Reached = missed == null ? at : null, Tried = !writes && missed != null },
        };
    }
}
