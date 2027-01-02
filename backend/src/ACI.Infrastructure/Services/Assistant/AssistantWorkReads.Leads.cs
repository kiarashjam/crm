using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantWorkReads
{
    private const string NoSource = "No source", NoTown = "No town", NoTag = "No tag", NoStep = "No step";

    private sealed class LeadFacts
    {
        public Guid Id { get; init; }
        public string Name { get; init; } = "";
        public string? Company { get; init; }
        public string? CompanyTown { get; init; }
        public string? Town { get; set; }
        public string? ContactPerson { get; init; }
        public string? Email { get; init; }
        public string? Phone { get; init; }
        public string Status { get; init; } = "";
        public string? Source { get; set; }
        public Guid? OwnerId { get; init; }
        public string? Owner { get; init; }
        public Guid MakerId { get; init; }
        public string? Maker { get; init; }
        public int? Score { get; init; }
        public bool IsConverted { get; init; }
        public bool Waits { get; init; }
        public DateTime CreatedAtUtc { get; init; }
        public DateTime? LastContactedAt { get; init; }
        public string? PipelineState { get; init; }
        public Guid? DealId { get; init; }

        public string State { get; set; } = "";
        public string? Step { get; set; }
        public string? Reason { get; set; }
        public ContractStand? Contract { get; set; }

        /// <summary>By the tracker and the contract. Whoever has read the talks says it again with them (<see cref="NextOf"/>).</summary>
        public LeadNextStep.Step? Next { get; set; }

        /// <summary>Said beside a town that is not their own.</summary>
        public string? TownIs { get; set; }

        /// <summary>Whether the tracker says that somebody tried to reach them, whatever came of it.</summary>
        public bool Tried => LeadPhases.Answer(PipelineState, "outreachStatus") is { Length: > 0 };
    }

    private static readonly Expression<Func<Lead, LeadFacts>> FactsOfLead = l => new LeadFacts
    {
        Id = l.Id,
        Name = l.Name,
        Company = l.Company != null ? l.Company.Name : null,
        CompanyTown = l.Company != null ? l.Company.Location : null,
        Town = l.City,
        ContactPerson = l.ContactPersonName,
        // A restaurant is reached through whoever runs it, as the app's own e-mails to it are.
        Email = l.ContactPersonEmail != null && l.ContactPersonEmail != "" ? l.ContactPersonEmail : l.Email,
        Phone = l.ContactPersonPhone != null && l.ContactPersonPhone != "" ? l.ContactPersonPhone : l.Phone,
        Status = l.Status,
        Source = l.Source,
        OwnerId = l.AssignedToUserId,
        Owner = l.AssignedToUser != null ? l.AssignedToUser.Name : null,
        MakerId = l.UserId,
        Maker = l.User.Name,
        Score = l.LeadScore,
        IsConverted = l.IsConverted,
        Waits = !l.IsConverted && l.FirstResponseAtUtc == null && l.FirstResponseDueAtUtc != null,
        CreatedAtUtc = l.CreatedAtUtc,
        LastContactedAt = l.LastContactedAt,
        PipelineState = l.PipelineState,
        DealId = l.ConvertedToDealId,
    };

    public async Task<Result<AssistantWorkList<AssistantLeadRow>>> LeadsAsync(Guid userId, Guid organizationId, AssistantLeadQuery query, CancellationToken ct = default)
    {
        var asked = new Asked(query);
        var here = await PlaceAsync(organizationId, ct);
        var all = _db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId);

        const string nearest = "closest_to_contract";
        var sort = asked.Word("sort", query.Sort, "newest", "oldest", "waiting_longest", "score", "name", "last_contact", nearest) ?? (query.WaitingOnly == true ? "waiting_longest" : query.QuietSince != null ? nearest : "newest");
        var groupBy = asked.Word("group", query.GroupBy, "status", "source", "owner", "month", "step", "loss_reason", "town", "tag");
        var aboutReasons = query.LossReason != null || groupBy == "loss_reason";
        // One rule for a list and for its groups, so that the same question has the same number: the open ones, or all when it
        // is about who came in a period, who has a status, or these very leads. Whom to call or to answer is asked of the open
        // ones in any period. What else there is stands beside it.
        var toDo = query.WaitingOnly == true || query.NotCalled == true || query.QuietSince != null;
        var state = asked.Word("state", query.State, "open", "lost", "converted", "all")
            ?? (aboutReasons ? "lost" : query.Ids != null || (query.From ?? query.To) != null && !toDo || query.Statuses is { Count: > 0 } ? "all" : "open");
        if (aboutReasons && state != "lost") asked.Refuse(DomainErrors.AssistantDoor.Unanswerable("Only lost leads have a reason. Ask for the lost ones."));
        asked.InOrder("from", query.From, "to", query.To);
        var steps = asked.PickAll("step", query.Steps, [.. LeadTracker.Steps.Select(s => s.Name), NoStep]);

        // The workspace's own lists, and what its leads still hold from before.
        var order = await _db.LeadStatuses.AsNoTracking().Where(s => s.OrganizationId == organizationId).OrderBy(s => s.DisplayOrder).Select(s => s.Name).ToListAsync(ct);
        var statuses = query.Statuses is not { Count: > 0 } ? null : asked.PickAll("status", query.Statuses, order.Union(await all.Select(l => l.Status).Distinct().ToListAsync(ct)).ToList());
        var sources = query.Sources is not { Count: > 0 } ? null : asked.PickAll("source", query.Sources,
            (await _db.LeadSources.AsNoTracking().Where(s => s.OrganizationId == organizationId).OrderBy(s => s.DisplayOrder).Select(s => s.Name).ToListAsync(ct))
                .Union(await all.Where(l => l.Source != null).Select(l => l.Source!).Distinct().ToListAsync(ct)).Append(NoSource).ToList());
        // Every reason that a lead was lost for: one that is not among those left is not one that nobody knows.
        var reasons = query.LossReason == null ? null : asked.PickTyped("reason", query.LossReason,
            (await JudgedAsync(all.Where(l => !l.IsConverted), here, userId, organizationId, ct)).Where(l => l.State == "lost").Select(l => l.Reason ?? NoReason).Distinct().ToList(), NoReason, "No lead was lost here with a reason written down.");
        // Few leads have a town of their own. The others are where their company is, and of the rest nobody can say.
        var towns = Blank(query.Town) == null ? null : asked.PickTown(query.Town,
            (await all.Select(l => new { l.City, Company = l.Company != null ? l.Company.Location : null }).Distinct().ToListAsync(ct)).Select(l => Blank(l.City) ?? Blank(l.Company)), "lead, and no lead's company,");

        var leads = all;
        if (asked.Ids(query.Ids) is { } ids) leads = leads.Where(l => ids.Contains(l.Id));
        // One rule for everybody, as for one's own under My work: also what somebody made and gave to nobody.
        var owner = MatchKeys.Fold(query.Owner);
        if (owner == "nobody") leads = leads.Where(l => l.AssignedToUserId == null);
        else if (owner != "" && (owner == "me" ? userId : await ColleagueAsync(asked, owner, organizationId, ct)) is Guid whose) leads = leads.Where(WorkScope.LeadOf(whose));
        if (state == "converted") leads = leads.Where(l => l.IsConverted);
        else if (state == "lost") leads = leads.Where(l => !l.IsConverted);
        if (query.From is DateOnly from) { var start = here.Start(from); leads = leads.Where(l => l.CreatedAtUtc >= start); }
        if (query.To is DateOnly to) { var end = here.Start(to.AddDays(1)); leads = leads.Where(l => l.CreatedAtUtc < end); }
        if (query.QuietSince is DateOnly since) { var start = here.Start(since); leads = leads.Where(l => l.CreatedAtUtc < start); }
        if (query.WaitingOnly == true) leads = leads.Where(l => !l.IsConverted && l.FirstResponseAtUtc == null && l.FirstResponseDueAtUtc != null);
        if (query.NotCalled == true) leads = NotCalled(leads);

        var tags = new List<(Guid LeadId, Guid? TagId, string Name)>();
        if (!string.IsNullOrWhiteSpace(query.Tag) || groupBy == "tag")
        {
            var known = await _db.Tags.AsNoTracking().Where(t => t.OrganizationId == organizationId).OrderBy(t => t.Name).Select(t => new { t.Id, t.Name }).ToListAsync(ct);
            var wanted = asked.Pick("tag", query.Tag, known, t => t.Name, t => t.Id)?.Select(t => t.Id).ToList();
            var worn = _db.RecordTags.Where(t => t.OrganizationId == organizationId && t.EntityType == RecordTypes.Lead);
            if (wanted != null) leads = leads.Where(l => worn.Any(t => t.RecordId == l.Id && wanted.Contains(t.TagId)));
            if (groupBy == "tag")
                tags = (await worn.Select(t => new { t.RecordId, t.TagId, t.Tag.Name }).ToListAsync(ct)).Select(t => (t.RecordId, (Guid?)t.TagId, t.Name)).ToList();
        }
        var wishes = asked.AreFew(query.AskedFor) && query.AskedFor is { Count: > 0 } wordings ? await WishesAsync(wordings, asked, here, userId, organizationId, ct) : null;
        if (asked.Refusal is { } refusal) return refusal;

        var fitting = (await JudgedAsync(leads, here, userId, organizationId, ct)).Where(l => wishes?.ContainsKey(l.Id) != false && (query.NotCalled != true || !l.Tried)
            && (steps?.Contains(MatchKeys.Fold(l.Step ?? NoStep)) ?? true)
            && (statuses?.Contains(MatchKeys.Fold(l.Status)) ?? true)
            && (sources?.Contains(MatchKeys.Fold(l.Source ?? NoSource)) ?? true)).ToList();
        // Whom nobody spoke to is told by what was put down, so where the question is about that, all of them are read. Of those
        // who wait for a first answer some have been met all the same, and "nobody has spoken to them" would be wrong of these.
        var byTalks = query.QuietSince != null || sort is "last_contact" or "score" or nearest;
        var spoken = !byTalks && query.WaitingOnly != true ? null : await LastTalks.OfLeadsAsync(_db, fitting.Select(l => l.Id).ToList(), userId, organizationId, here.Zone, ct);
        if (query.QuietSince is DateOnly quietSince) { var start = here.Start(quietSince); fitting = fitting.Where(l => !(spoken![l.Id].At >= start)).ToList(); }
        DateTime AloneSince(LeadFacts l) => spoken![l.Id].At ?? l.CreatedAtUtc;

        bool InState(LeadFacts l) => state == "all" || l.State == state;
        bool InTown(LeadFacts l) => towns?.Contains(MatchKeys.Fold(l.Town ?? NoTown)) ?? true;
        // Not whose it is: "Lambert" is not everybody who was given to Sam Lambert.
        bool HasWords(LeadFacts l) => asked.Words.AreIn(l.Name, l.Company, l.Town, l.ContactPerson);
        bool HasReason(LeadFacts l) => reasons?.Contains(MatchKeys.Fold(l.Reason ?? NoReason)) ?? true;
        var inTown = fitting.Where(l => InState(l) && HasReason(l) && InTown(l)).ToList();
        var found = inTown.Where(HasWords).ToList();
        var nowhere = towns == null || towns.Contains(MatchKeys.Fold(NoTown)) ? [] : fitting.Where(l => InState(l) && HasReason(l) && l.Town == null && HasWords(l)).ToList();
        // With a name to go by, those of whom nobody can say it are worth looking through.
        var anyTown = found.Count == 0 && asked.Words.Any && nowhere.Count > 0;
        if (anyTown) asked.Say($"None with this name is known to be from there. Listed {(nowhere.Count == 1 ? "is one" : $"are {nowhere.Count}")} of whom nobody wrote down the town or the company's: {(nowhere.Count == 1 ? "it may be the one" : "any of them may be")}.");
        else if (nowhere.Count > 0) asked.Say($"Not in this list: {nowhere.Count} more of whom nobody wrote down the town or the company's.");
        if (towns is { Count: > 0 } && found.Count == 0 && asked.Words.Any) asked.Say($"{(inTown.Count == 1 ? "1 lead is" : $"{inTown.Count} leads are")} from there, whatever the words.");
        if (anyTown) found = nowhere;
        asked.Say(asked.Words.Left(found.Count));
        if (wishes is { Count: > 0 } && found.Count == 0) asked.Say($"{(wishes.Count == 1 ? "1 lead" : $"{wishes.Count} leads")} asked for it, open or not, but none that the filters leave.");
        if (reasons != null && found.Count == 0 && asked.Note == null) asked.Say("Leads were lost for this reason, but none that the other filters leave.");
        // Many a call is only written down in a note, and "nobody has called any of them" would be said of these too.
        var alone = spoken == null ? [] : found.Where(l => spoken[l.Id].At == null).ToList();
        if (alone.Count(l => spoken![l.Id].Note != null) is > 0 and var noted) asked.Say($"Of the {alone.Count} without any contact written down, {noted} {(noted == 1 ? "has" : "have")} a note, which may tell of a call or a visit.");
        var longAgo = here.Start(here.DayOf(here.Now).AddDays(-LongAgoDays));
        bool AskedLongAgo(LeadFacts l) => wishes?[l.Id].At < longAgo;

        var answer = new AssistantWorkList<AssistantLeadRow>(found.Count, asked.Page, null)
        {
            State = state, GivenToNobody = found.Count(l => l.OwnerId == null), Note = asked.Note, NeverContacted = spoken == null ? null : alone.Count, AskedLongAgo = wishes == null ? null : found.Count(AskedLongAgo),
            Order = sort switch { nearest => NearestOrder, "score" => wishes == null ? BestOrder : BestWishesOrder, _ => null },
            OtherStates = state != "open" ? null : fitting.Where(l => !InState(l) && (anyTown ? l.Town == null : InTown(l)) && HasWords(l)).GroupBy(l => l.State).ToDictionary(g => g.Key, g => g.Count()),
            // Without the talks nobody can say of all whether a first call is still to come.
            AllHave = AllHave(found, ("status", l => l.Status), ("step", l => l.Step), ("nextStep", l => spoken != null ? NextOf(l, spoken[l.Id], here)?.Action : l.Next?.Kind == ContractStand.FirstCall ? null : l.Next?.Action), ("source", l => l.Source), ("owner", l => l.Owner ?? "nobody"),
                ("lastContact", l => spoken?[l.Id].In(here.Zone))),
        };
        // What became of those who came can only be told where nobody is left out.
        var tell = groupBy is "source" or "owner" or "month" or "town" or "tag" && state == "all" ? await OutcomesAsync(found, userId, organizationId, here, ct) : null;
        if (groupBy == "tag")
        {
            // One lead counts at each of its tags.
            var of = tags.ToLookup(t => t.LeadId, t => (t.TagId, t.Name));
            var (groups, more) = Grouped(asked, found.SelectMany(l => of[l.Id].DefaultIfEmpty((null, NoTag)).Select(tag => (Lead: l, Tag: tag))), t => t.Tag, tell: tell == null ? null : (group, rows) => tell(group, rows.Select(r => r.Lead).ToList()));
            answer = answer with { Groups = groups, MoreGroups = more };
        }
        else if (groupBy != null || (query.QuietSince != null && asked.Page == 1))
        {
            // Of whom nobody contacted there is often more than a page. How they stand says how many of them matter most.
            var (groups, more) = Grouped(asked, found, l => (groupBy ?? "status") switch
            {
                "status" => (null, l.Status),
                "source" => (null, l.Source ?? NoSource),
                "owner" => l.OwnerId is Guid given ? (given, l.Owner ?? "?") : (l.MakerId, l.Maker ?? "?"),
                "step" => (null, l.Step ?? NoStep),
                "loss_reason" => (null, l.Reason ?? NoReason),
                "town" => (null, l.Town ?? NoTown),
                _ => (null, MonthOf(here.DayOf(l.CreatedAtUtc))),
            }, months: groupBy == "month", (group, of) => (tell?.Invoke(group, of) ?? group) with { GivenToNobody = groupBy == "owner" ? of.Count(l => l.OwnerId == null) : null },
                inOrder: groupBy switch { "status" or null => (_, status) => StatusPlace(status), "step" => (_, step) => PlaceIn([.. LeadTracker.Steps.Select(s => s.Name)], step), _ => null });
            answer = answer with { Groups = groups, MoreGroups = more, MonthOf = groupBy == "month" ? "came" : null };
        }
        if (groupBy != null && query.Take == null || asked.Take == 0) return answer;

        var inOrder = (sort switch
        {
            "oldest" => found.OrderBy(l => l.CreatedAtUtc),
            "waiting_longest" => found.OrderByDescending(l => l.Waits).ThenBy(l => l.CreatedAtUtc),
            // Whom to call first is the question behind it, and a wish of June would stand second.
            "score" => found.OrderBy(AskedLongAgo).ThenByDescending(l => l.Score ?? int.MinValue).ThenBy(AloneSince),
            "name" => found.OrderBy(l => MatchKeys.Fold(l.Name), StringComparer.Ordinal),
            // Whom nobody has spoken to for longest first: whoever was never contacted has waited since they came.
            "last_contact" => found.OrderBy(AloneSince),
            nearest => found.OrderByDescending(Nearness).ThenBy(AloneSince),
            _ => found.OrderByDescending(l => l.CreatedAtUtc),
        }).ThenBy(l => l.Id);
        var page = PageOf(asked, inOrder);
        // A few rules make the score, so many share one: ten of twenty-five would be told as "the best".
        bool Equals(LeadFacts one) => one.Score == page[^1].Score && AskedLongAgo(one) == AskedLongAgo(page[^1]);
        if (sort == "score" && page.Count > 0 && page[^1].Score is var points && inOrder.Skip((asked.Page - 1) * asked.Take + page.Count).Count(Equals) is > 0 and var after)
            asked.Say($"{found.Count(Equals)} of these leads have {(points is int n ? $"{n} points" : "no score")}, like the last one shown, and {after} of those are not shown: do not call the ones shown the best of them, the score does not say which is better.");
        // One that the workspace does not have any more stands beside the one that took its place.
        int StatusPlace(string status) => PlaceIn(order, status) is var at && at < order.Count || LeadStatusVocabulary.StageIndex(status) is not (>= 0 and var stage) ? at : PlaceIn(order, LeadStatusVocabulary.Default[stage]);
        var stopped = await StoppedAsync(page, organizationId, ct);
        var last = spoken ?? await LastTalks.OfLeadsAsync(_db, page.Select(l => l.Id).ToList(), userId, organizationId, here.Zone, ct);
        var words = await WordsOfAsync(page, last, organizationId, here, ct);
        var askedIn = wishes == null ? null : await EntriesAsync(page.Select(l => wishes[l.Id].Entry).OfType<Guid>().ToList(), page.Count <= WithWords, organizationId, ct);
        if (page.Count > WithWords) asked.Say($"What they asked for and what was last written about them is only on a page of {WithWords} or fewer.");
        return answer with
        {
            Note = asked.Note,
            Items = page.Select(l => new AssistantLeadRow(
                l.Id, l.Name, l.Company, l.Town, l.TownIs, l.Phone, l.Email, l.State, l.Status, l.Step, NextOf(l, last[l.Id], here)?.Action, l.Source, l.Owner, l.OwnerId == null ? l.Maker : null, here.DayOf(l.CreatedAtUtc), l.Waits ? here.DaysSince(l.CreatedAtUtc) : null,
                last[l.Id].In(here.Zone), byTalks ? here.DayOf(AloneSince(l)) : null, l.Score, l.Reason, stopped.Contains(l.Id), l.Contract?.In(here.Zone),
                words(l.Id).Ours, words(l.Id).Theirs) { AskedIn = wishes?[l.Id].Entry is Guid entry ? askedIn!.GetValueOrDefault(entry) : null }).ToList(),
        };
    }

    /// <summary>After so many days a wish can be another month's, or settled.</summary>
    private const int LongAgoDays = 30;

    /// <summary>When a lead last asked for something, and the entry that says so, when it was not in their own message.</summary>
    private sealed record Wish(DateTime At, Guid? Entry);

    /// <summary>Every lead that asked for what one of these wordings says. When there is none, how many have each word alone.</summary>
    private async Task<Dictionary<Guid, Wish>> WishesAsync(IReadOnlyList<string> wordings, Asked asked, Place here, Guid userId, Guid organizationId, CancellationToken ct)
    {
        var each = await _search.InTextsAsync(wordings, userId, organizationId, ct);
        if (each.Count == 0) asked.Refuse(DomainErrors.AssistantDoor.Unanswerable("Say in words what they asked for."));
        if (asked.Refusal != null) return [];
        var leads = await _db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId).Select(l => new { l.Id, l.ConvertedToContactId, l.CreatedAtUtc }).ToListAsync(ct);
        var became = leads.Where(l => l.ConvertedToContactId != null).ToLookup(l => l.ConvertedToContactId!.Value, l => l.Id);
        var tomorrow = here.Start(here.DayOf(here.Now).AddDays(1));

        var wishes = await WithAsync(each.SelectMany(words => words.Select(w => w.In).Aggregate<IEnumerable<Guid>>((all, one) => all.Intersect(one))));
        if (wishes.Count > 0) return wishes;
        var alone = new List<string>();
        foreach (var words in each.Where(w => w.Count > 1))
        {
            var counts = new List<string>();
            foreach (var word in words) counts.Add($"\"{word.Word}\" {(await WithAsync(word.In)).Count}");
            alone.Add(string.Join(", ", counts));
        }
        asked.Say($"No lead wrote this, and nobody wrote it down of one.{(alone.Count == 0 ? null : $" Leads with each word alone: {string.Join("; ", alone)}.")} "
            + "Ask again in other words before you say that nobody wants it: people write in French, German and English.");
        return wishes;

        async Task<Dictionary<Guid, Wish>> WithAsync(IEnumerable<Guid> texts)
        {
            var ids = texts.Distinct().ToList();
            // What the team plans for a later day is nobody's wish. A request from the website stands under the day of the meeting, and was written before.
            var entries = (await _db.TimelineOf(userId, organizationId).Where(a => ids.Contains(a.Id) && (a.LeadId != null || a.ContactId != null))
                .Select(a => new { a.Id, a.LeadId, a.ContactId, a.OccurredAtUtc, RequestedAtUtc = _db.MeetingBookings.Where(m => m.Id == a.Id).Select(m => (DateTime?)m.CreatedAtUtc).FirstOrDefault() }).ToListAsync(ct))
                .Where(a => (a.RequestedAtUtc ?? a.OccurredAtUtc) < tomorrow);
            var inTheirs = ids.ToHashSet();
            return leads.Where(l => inTheirs.Contains(l.Id)).Select(l => (Lead: l.Id, Wish: new Wish(l.CreatedAtUtc, null)))
                .Concat(entries.SelectMany(e => (e.LeadId is Guid lead ? [lead] : became[e.ContactId!.Value]).Select(id => (Lead: id, Wish: new Wish(e.RequestedAtUtc ?? e.OccurredAtUtc, e.Id)))))
                .GroupBy(w => w.Lead, w => w.Wish).ToDictionary(g => g.Key, g => g.MaxBy(w => w.At)!);
        }
    }

    /// <summary>These entries as a record's page gives them, but of a request from the website the person's own words and not the app's.</summary>
    private async Task<Dictionary<Guid, LookHistoryDto>> EntriesAsync(IReadOnlyCollection<Guid> ids, bool withText, Guid organizationId, CancellationToken ct)
    {
        var entries = await _db.Activities.AsNoTracking().Where(a => ids.Contains(a.Id)).ReadAsync(_db, organizationId, 0, ids.Count, sales: false, null, ct);
        var requests = await _db.MeetingBookings.AsNoTracking().Where(m => ids.Contains(m.Id))
            .Select(m => new { m.Id, m.BookingId, Report = _db.Activities.Where(a => a.Id == m.Id).Select(a => a.Body).FirstOrDefault() }).ToDictionaryAsync(m => m.Id, m => MeetingBookingService.MessageIn(m.Report, m.BookingId), ct);
        return entries.ToDictionary(e => e.Id!.Value, e => e with { On = null, Text = !withText ? null : requests.TryGetValue(e.Id!.Value, out var typed) ? LookText.Clip(typed) : e.Text });
    }

    /// <summary>On a longer page the words of each would push the others out of the answer.</summary>
    private const int WithWords = 30;

    /// <summary>The first words of what each of them asked for, and of what was last written about them.</summary>
    private async Task<Func<Guid, (string? Ours, AssistantTheirWords? Theirs)>> WordsOfAsync(IReadOnlyCollection<LeadFacts> page, IReadOnlyDictionary<Guid, LastTalk> last, Guid organizationId, Place here, CancellationToken ct)
    {
        const int letters = 160;
        if (page.Count > WithWords) return _ => (null, null);
        var ids = page.Select(l => l.Id).ToList();
        var messages = await _db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && ids.Contains(l.Id)).Select(l => new { l.Id, l.Description }).ToDictionaryAsync(l => l.Id, l => LookText.Clip(l.Description, letters), ct);
        var words = await LastTalks.WordsAsync(_db, ids.Select(id => last[id]), organizationId, here.Zone, ct, letters);
        return id =>
        {
            var (ours, theirs) = words(last[id]);
            return (ours, messages[id] is { } message ? new(theirs?.LastEntry, message) : theirs);
        };
    }

    /// <summary>Those whom nobody of the team has phoned, as far as anybody put it down. Whom the tracker says they tried to reach is left out by <see cref="LeadFacts.Tried"/>.</summary>
    private IQueryable<Lead> NotCalled(IQueryable<Lead> leads) => leads.Where(l => !l.IsConverted
        && !_db.Activities.Any(a => (a.LeadId == l.Id || (l.ConvertedToContactId != null && a.ContactId == l.ConvertedToContactId)) && a.Type == "call" && (a.Direction != ActivityFacts.Inbound || a.Outcome == "connected")));

    /// <summary>What became of the leads of a group: how many got how far, and what was won with them.</summary>
    private async Task<Func<AssistantWorkGroup, List<LeadFacts>, AssistantWorkGroup>> OutcomesAsync(IReadOnlyCollection<LeadFacts> leads, Guid userId, Guid organizationId, Place here, CancellationToken ct)
    {
        var ids = leads.Where(l => l.DealId != null).Select(l => l.DealId!.Value).ToList();
        var won = await _db.Deals.AsNoTracking().VisibleTo(_db, userId, organizationId)
            .Where(d => ids.Contains(d.Id) && (d.IsWon == true || (d.IsWon == null && d.DealStage != null && d.DealStage.IsWon)))
            .Select(d => new { d.Id, d.Amount, d.Currency }).ToDictionaryAsync(d => d.Id, ct);
        return (group, of) =>
        {
            var deals = of.Where(l => l.DealId is Guid deal && won.ContainsKey(deal)).Select(l => won[l.DealId!.Value]).ToList();
            return group with
            {
                // As the app's own funnel counts them (LeadOpsService).
                Outcome = new(of.Count(l => l.IsConverted || LeadStatusVocabulary.ReachedStage(l.Status, "Contract Pending")), of.Count(l => l.IsConverted), deals.Count,
                    Sum(deals.Select(d => (here.CurrencyOf(d.Currency), d.Amount)))),
            };
        };
    }

    /// <summary>Those of them who have asked not to be contacted.</summary>
    private Task<HashSet<Guid>> StoppedAsync(IEnumerable<LeadFacts> leads, Guid organizationId, CancellationToken ct) =>
        DoNotContactRules.LeadsAsync(_db, organizationId, leads.Select(l => l.Id).ToList(), ct);

    /// <summary>Where a name stands in a list that has an order; after all of them when it is not in it.</summary>
    private static int PlaceIn(IReadOnlyList<string> order, string name) => order.TakeWhile(o => MatchKeys.Fold(o) != MatchKeys.Fold(name)).Count();

    private const string BestOrder = "The highest score first, and among equals whoever was left alone for longest.",
        BestWishesOrder = "First those who asked for it in the last 30 days, then the others: each the highest score first, and among equals whoever was left alone for longest.",
        NearestOrder = "First whoever has signed and waits for our signature, then who has our contract, then whose step is the contract, then who has signed, then who was met, each the longest left alone first.";

    /// <summary>How near a lead is to a contract, by the contract itself, or else by whichever of tracker and status says more: people keep one of the two.</summary>
    private static int Nearness(LeadFacts lead) => lead.Contract switch
    {
        _ when lead.State != "open" => 0,
        { WaitsForUs: true } => 6,
        { WaitsForThem: true } => 5,
        { HasEnded: true } => 4,
        { Status: ContractStatuses.Countersigned } => 3,
        _ => Math.Max(LeadPhases.Current(lead.PipelineState) switch { 3 => 4, 4 => 5, 5 => 3, var phase => phase },
            lead.Status switch { "Awaiting Signature" => 5, "Contract Pending" => 4, LeadStatusVocabulary.Signed => 3, "Connected" => 2, _ => 1 }),
    };

    private static LeadNextStep.Step? NextOf(LeadFacts lead, LastTalk talk, Place here)
    {
        // One lost by its status alone has nothing on its tracker, which would say to call them for the first time.
        if (lead.Step == null) return null;
        var (last, today) = (lead.LastContactedAt is DateTime spoke ? here.DayOf(spoke) : (DateOnly?)null, here.DayOf(here.Now));
        return lead.State == "open" ? ContractStand.NextStep(lead.PipelineState, lead.Contract, talk, last, today) : LeadNextStep.For(lead.PipelineState, lead.IsConverted, last, today);
    }

    /// <summary>These leads, with what their status, their tracker and the contract with them say together: whether each is lost, where it is, and what to do next.</summary>
    private async Task<List<LeadFacts>> JudgedAsync(IQueryable<Lead> leads, Place here, Guid userId, Guid organizationId, CancellationToken ct)
    {
        var rows = await leads.Select(FactsOfLead).ToListAsync(ct);
        // Of all leads and not only of these: a list of so many ids costs SQL Server more than the few rows that are too many.
        var contracts = (await ContractsIn(userId, organizationId).Where(c => c.LeadId != null && c.Status != ContractStatuses.Draft).Select(ContractDays.Of).ToListAsync(ct)).ToLookup(c => c.LeadId!.Value);
        foreach (var lead in rows)
        {
            lead.Town = Blank(lead.Town);
            if (lead.Town == null && Blank(lead.CompanyTown) is { } place) (lead.Town, lead.TownIs) = (place, "their company's");
            lead.Source = Blank(lead.Source);
            lead.State = lead.IsConverted ? "converted" : LeadStatusDerivation.IsLost(lead.Status, lead.PipelineState) ? "lost" : "open";
            if (lead.State == "open") lead.Step = LeadTracker.Steps[LeadPhases.Current(lead.PipelineState) - 1].Name;
            else if (LeadStatusDerivation.DeriveStage(LeadStatusDerivation.ParsePipeline(lead.PipelineState)) is { Terminal: true } said && lead.State == "lost")
                (lead.Step, lead.Reason) = (LeadTracker.Steps[said.Phase - 1].Name, LeadTracker.LossReason(lead.PipelineState));
            lead.Contract = ContractStand.Of(contracts[lead.Id], lead.PipelineState, here.Zone);
            lead.Next = NextOf(lead, LastTalk.None, here);
        }
        return rows;
    }
}
