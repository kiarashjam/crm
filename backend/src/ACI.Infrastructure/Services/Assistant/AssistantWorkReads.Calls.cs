using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using TaskStatus = ACI.Domain.Enums.TaskStatus;

namespace ACI.Infrastructure.Services.Assistant;

public sealed partial class AssistantWorkReads
{
    private const string HaveContract = "has our contract, not signed", AskedForSomething = "asked for something", NotReached = "tried, not reached",
        WaitForAnswer = "waits for a first answer", NeverContacted = "never contacted", LongAgo = "longest without contact",
        Signed = "signed already", OurTurn = "signed, and waits for our signature", ContractEnded = "contract declined or voided", Stopped = "asked not to be contacted", MeetsUs = "meeting planned", LaterOn = "to be contacted again later", IsATask = "a call to them is a task already", SpokenToday = "spoken to today already";

    private static readonly string[] CallGroups = [HaveContract, AskedForSomething, NotReached, WaitForAnswer, NeverContacted, LongAgo];

    private const string CallOrder = "First whoever has our contract and has not signed, then who asked for something or was to hear from us again, then whom nobody reached, each the longest first. "
        + "Then who waits for a first answer, the longest first, then the others nobody contacted yet, the newest first, then those nobody was in touch with for longest.";

    /// <summary>Whether to phone a lead, and why.</summary>
    /// <param name="Group">One of <see cref="CallGroups"/>, or why they are not in the list.</param>
    /// <param name="Since">What the list goes by within a group.</param>
    /// <param name="AgainDue">The day on which they were to hear from us again, once it has passed and nobody has reached them since.</param>
    private sealed record CallReason(string Group, DateTime Since, string Why, DateOnly? AgainDue = null)
    {
        public int Place => Array.IndexOf(CallGroups, Group);
    }

    /// <summary>
    /// The leads to phone. The next step of a tracker says "call" of everybody whose tracker is empty, also of somebody who has signed,
    /// so this goes by all that was put down: contracts, meetings, tasks, what they wrote and when anybody last spoke to them.
    /// </summary>
    private async Task<Result<object>> CallsAsync(Asked asked, Place here, Scope scope, CancellationToken ct)
    {
        var leads = LeadsOf(scope).Where(l => !l.IsConverted);
        if (scope.Record is { Id: var id }) leads = leads.Where(l => l.Id == id);
        var open = (await JudgedAsync(leads, here, scope.UserId, scope.OrganizationId, ct)).Where(l => l.State == "open" && asked.Words.AreIn(l.Name, l.Company, l.Town, l.ContactPerson)).ToList();
        var ids = open.Select(l => l.Id).ToList();

        var talks = await LastTalks.OfLeadsAsync(_db, ids, scope.UserId, scope.OrganizationId, here.Zone, ct);
        var stopped = await DoNotContactRules.LeadsAsync(_db, scope.OrganizationId, ids, ct);
        var meetings = (await _db.MeetingBookings.AsNoTracking().Where(m => m.OrganizationId == scope.OrganizationId && m.StartsAtUtc > here.Now
                && (m.Status == MeetingBookingStatuses.Requested || m.Status == MeetingBookingStatuses.Booked))
            .Select(m => new { m.LeadId, m.Status, m.StartsAtUtc, m.CreatedAtUtc }).ToListAsync(ct)).ToLookup(m => m.LeadId);
        var tasks = (await _db.TaskItems.AsNoTracking().VisibleTo(_db, scope.UserId, scope.OrganizationId)
            .Where(t => t.LeadId != null && !t.Completed && t.Status != TaskStatus.Completed && t.Status != TaskStatus.Cancelled)
            .Select(t => new { LeadId = t.LeadId!.Value, t.Title }).ToListAsync(ct)).Where(t => SaysToPhone(t.Title)).Select(t => t.LeadId).ToHashSet();
        var today = here.DayOf(here.Now);

        CallReason? Reason(LeadFacts lead)
        {
            var (talk, asksFor, step) = (talks[lead.Id], meetings[lead.Id].OrderBy(m => m.StartsAtUtc).FirstOrDefault(), lead.Next?.Kind);
            string Ago(DateTime at) => $"{here.DayOf(at):yyyy-MM-dd} ({LookText.Count(here.DaysSince(at), "day", "days")})";
            static CallReason Not(string group) => new(group, default, "");

            if (stopped.Contains(lead.Id)) return Not(Stopped);
            if (lead.Contract?.WaitsForUs == true) return Not(OurTurn);
            if (lead.Contract?.Status == ContractStatuses.Countersigned || LeadPhases.Answer(lead.PipelineState, "contractSigned") == "yes" || LeadStatusVocabulary.ReachedStage(lead.Status, "Signed"))
                return Not(Signed);
            if (lead.Contract?.HasEnded == true) return Not(ContractEnded);
            if (tasks.Contains(lead.Id)) return Not(IsATask);
            if (talk.Spoke is DateTime spoke && here.DayOf(spoke) == today && !(talk.They?.At > spoke)) return Not(SpokenToday);

            var (again, tracked) = (LeadTracker.FollowUpDay(lead.PipelineState), LeadTracker.LastContact(lead.PipelineState, today)?.Day);
            // Whoever writes a call down seldom changes the tracker with it, so its reason is over once they were reached on that day or later.
            bool Over(DateOnly? day) => talk.Reached is DateTime at && day is DateOnly since && here.DayOf(at) >= since;
            var due = again < today && !Over(again) ? again : null;
            if (lead.Contract is { } contract) return new(HaveContract, contract.Since ?? talk.At ?? lead.CreatedAtUtc, contract.In(here.Zone), due);
            if (again > today) return Not(LaterOn);
            if (asksFor?.Status == MeetingBookingStatuses.Booked || step is "prepare_meeting" or "hold_meeting") return Not(MeetsUs);
            if (asksFor != null) return new(AskedForSomething, asksFor.CreatedAtUtc, $"asked on the website for a meeting on {here.DayOf(asksFor.StartsAtUtc):yyyy-MM-dd} at {LookText.Time(asksFor.StartsAtUtc, here.Zone)}, and nobody has answered", due);
            // The tracker has only the day, which is kept as its beginning.
            if (talk.They is { } they && !(talk.At >= they.At))
                return new(AskedForSomething, they.At, $"{they.How} on {Ago(they.At)}, {(talk.Reached == here.Start(here.DayOf(they.At)) ? "the day on which the tracker says that they were reached: which came first is not written down" : "and nobody has been in touch since")}", due);
            if (again is DateOnly day && !Over(day)) return new(AskedForSomething, here.Start(day), $"was to hear from us again on {Ago(here.Start(day))}", due);
            // They asked for it in the very talk that the tracker names, so only a later one is an answer.
            if (step == "book_meeting" && again == null && !Over(tracked?.AddDays(1))) return new(AskedForSomething, talk.At ?? lead.CreatedAtUtc, "asked to hear from us again, no day written down");
            if (step == "reschedule") return new(AskedForSomething, talk.At ?? lead.CreatedAtUtc, "missed the meeting, and no new one is written down");
            if (step == "try_again" && !Over(tracked)) return new(NotReached, talk.At ?? lead.CreatedAtUtc, "nobody reached them at the last try");
            // What the others need first is no call: an outcome to write down, a contract to send.
            if (step is not ("start_outreach" or "book_meeting" or "try_again")) return null;
            if (talk.At is DateTime last) return new(LongAgo, last, $"nobody has been in touch since {Ago(last)}");
            return lead.Waits ? new(WaitForAnswer, lead.CreatedAtUtc, $"came on {Ago(lead.CreatedAtUtc)} and waits for a first answer") : new(NeverContacted, lead.CreatedAtUtc, $"came on {Ago(lead.CreatedAtUtc)}, and no call, meeting or e-mail is written down");
        }

        var judged = open.Select(l => (Lead: l, Reason: Reason(l))).Where(l => l.Reason != null).Select(l => (l.Lead, Reason: l.Reason!)).ToList();
        var found = judged.Where(l => l.Reason.Place >= 0).ToList();
        var inOrder = found.OrderBy(l => l.Reason.Place).ThenBy(l => l.Reason.Group == NeverContacted ? -l.Reason.Since.Ticks : l.Reason.Since.Ticks).ThenBy(l => l.Lead.Id);
        var page = PageOf(asked, inOrder);
        var words = await LastTalks.WordsAsync(_db, page.Select(l => talks[l.Lead.Id]), scope.OrganizationId, here.Zone, ct);
        var elsewhere = open.Count - judged.Count;
        return PageOf(asked, scope, found, inOrder, l =>
        {
            var talk = talks[l.Lead.Id];
            var (ours, theirs) = words(talk);
            // That nothing is written down is said once: these two reasons say it already.
            var isSaid = l.Reason.Group is WaitForAnswer or NeverContacted && talk.Note == null;
            return new AssistantCallRow(l.Lead.Id, l.Lead.Name, l.Lead.Company, l.Lead.Phone, string.IsNullOrWhiteSpace(l.Lead.Phone) ? l.Lead.Email : null, l.Reason.Why, l.Lead.Status, l.Lead.Owner,
                isSaid ? null : talk.In(here.Zone), ours, theirs, l.Reason.AgainDue);
        }) with
        {
            Order = CallOrder,
            NotListed = LookText.Join("; ", [.. judged.Where(l => l.Reason.Place < 0).GroupBy(l => l.Reason.Group).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key}: {NamesOf(g.Select(l => l.Lead.Name).ToList())}"),
                elsewhere == 0 ? null : $"something other than a call comes next: {elsewhere}"]),
            GivenToNobody = found.Count(l => l.Lead.OwnerId == null),
            AgainOverdue = found.Count(l => l.Reason.AgainDue != null),
            Groups = CallGroups.Select(group => new AssistantWorkGroup(group, found.Count(l => l.Reason.Group == group))).Where(g => g.Count > 0).ToList(),
        };
    }

    /// <summary>A few of them by name, and else how many.</summary>
    private static string NamesOf(IReadOnlyCollection<string> names) => names.Count <= 5 ? string.Join(", ", names.Order(StringComparer.Ordinal)) : $"{names.Count}";
}
