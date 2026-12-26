using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Domain.Entities;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>The days of a contract, without its text.</summary>
internal sealed record ContractDays(Guid? LeadId, string Status, DateTime CreatedAtUtc, DateTime? SentAtUtc, DateTime? FirstViewedAtUtc, DateTime? ClientSignedAtUtc, DateTime? CounterSignedAtUtc, DateTime UpdatedAtUtc)
{
    public static readonly Expression<Func<Contract, ContractDays>> Of = c => new ContractDays(c.LeadId, c.Status, c.CreatedAtUtc, c.SentAtUtc, c.FirstViewedAtUtc, c.ClientSignedAtUtc, c.CounterSignedAtUtc, c.UpdatedAtUtc);

    /// <summary>When it was sent, signed by them, signed by us, or ended, as its status says. Nothing changes on it any more once it has ended.</summary>
    public DateTime Since => Status switch
    {
        ContractStatuses.Sent => SentAtUtc,
        ContractStatuses.SignedByClient => ClientSignedAtUtc,
        ContractStatuses.Countersigned => CounterSignedAtUtc,
        _ => null,
    } ?? UpdatedAtUtc;
}

/// <summary>How our contract with a lead stands: by the contract itself, or by the tracker where CadenceE has none, or one that has ended and another one went out since.</summary>
/// <param name="Status">One of <see cref="ContractStatuses"/>, and never a draft.</param>
/// <param name="Since">As <see cref="ContractDays.Since"/>; null when the tracker names no day.</param>
internal sealed record ContractStand(string Status, DateTime? Since, DateTime? Opened = null, bool ByTracker = false)
{
    /// <summary>
    /// The newest of these contracts, or else what the tracker says; null when there was none. When that one has ended
    /// and the tracker names a later day, another one went out since, from somewhere else.
    /// </summary>
    public static ContractStand? Of(IEnumerable<ContractDays> contracts, string? tracker, TimeZoneInfo zone)
    {
        var newest = contracts.Where(c => c.Status != ContractStatuses.Draft).MaxBy(c => c.SentAtUtc ?? c.CreatedAtUtc);
        var stand = newest == null ? null : new ContractStand(newest.Status, newest.Since, newest.FirstViewedAtUtc);
        if (stand is { HasEnded: false } || LeadTracker.Contract(tracker) is not { } said) return stand;
        var day = said.Signed ? said.SignedOn : said.Sent;
        if (stand != null && !((day ?? said.Sent) > RegionalSettings.TodayIn(zone, stand.Since!.Value))) return stand;
        return new(said.Signed ? ContractStatuses.Countersigned : ContractStatuses.Sent, day is DateOnly on ? RegionalSettings.StartOfDayUtc(on, zone) : null, ByTracker: true);
    }

    /// <summary>The step of a tracker that nobody has begun.</summary>
    public const string FirstCall = "start_outreach";

    public bool WaitsForThem => Status == ContractStatuses.Sent;
    public bool WaitsForUs => Status == ContractStatuses.SignedByClient;
    public bool HasEnded => Status is ContractStatuses.Declined or ContractStatuses.Voided;

    /// <summary>In words: "has had our contract since 2026-12-05 (20 days) and has not signed".</summary>
    public string In(TimeZoneInfo zone)
    {
        if (Since is not DateTime since) return $"the tracker says that {(WaitsForThem ? "our contract is with them and not signed, but not since when" : "they signed, but not when")}";
        var (day, days) = (LookText.Day(since, zone), LookText.DaysSince(since, zone));
        // On the tracker anybody can put down a day that is still to come.
        if (days < 0) return $"the tracker says that {(WaitsForThem ? "our contract goes to them" : "they sign")} on {day}";
        return Status switch
        {
            ContractStatuses.Sent => $"has had our contract since {day} ({LookText.Count(days, "day", "days")})"
                + $"{(Opened is DateTime opened ? $", opened it on {LookText.Day(opened, zone)}," : ByTracker ? ", by the tracker," : "")} and has not signed",
            ContractStatuses.SignedByClient => $"they signed on {day}, waits for our signature",
            ContractStatuses.Countersigned => ByTracker ? $"signed on {day}, by the tracker" : $"signed by both, by us on {day}",
            ContractStatuses.Declined => $"they declined it on {day}",
            _ => $"voided on {day}",
        };
    }

    /// <summary>The same of somebody who did not sign it, by the tracker alone, which knows when it went to them and not when they said no.</summary>
    public static string NotSigned(DateOnly? sent) =>
        sent is DateOnly day ? $"got our contract on {day:yyyy-MM-dd} and did not sign, by the tracker" : "the tracker says that they did not sign our contract, but not when they got it";

    /// <summary>
    /// What to do next with an open lead, as the app says it, but by all that was put down: a tracker that nobody kept
    /// says "first call" also of somebody whom the team has met, or who has our contract.
    /// </summary>
    /// <param name="lastContact">The lead's own day of it, as the app takes it.</param>
    public static LeadNextStep.Step? NextStep(string? tracker, ContractStand? contract, LastTalk talk, DateOnly? lastContact, DateOnly today)
    {
        LeadNextStep.Step? From(int phase) => LeadNextStep.For(tracker, false, lastContact, today, phase);
        var step = From(1);
        if (step?.Kind == "hold_meeting") return step;
        if (contract?.WaitsForUs == true) return new(4, "countersign", "Countersign the contract. They have signed it.", "Their signature is there, and ours is missing.", 89);
        // One that has ended still stands on the tracker as sent, and the decision is to be made again.
        if (contract?.HasEnded == true) return LeadNextStep.For(null, false, lastContact, today, from: 3)! with { Because = "The contract has ended, and nothing was decided since." };
        // A tracker that names no day of the contract is to be filled in.
        if (contract != null) return From(contract.Since == null ? 3 : contract.WaitsForThem ? 4 : 5);
        if (step?.Kind != FirstCall || (talk.Spoke == null && !talk.Tried)) return step;
        // As if the talk stood on the tracker too, but below a first call: nobody waits for an old talk to be put down there.
        return talk.Spoke != null
            ? LeadNextStep.For("""{"outreachStatus":"contacted"}""", false, lastContact, today)! with { Priority = step.Priority - 5 }
            : LeadNextStep.For("""{"outreachStatus":"attempted_no_answer"}""", false, lastContact, today);
    }
}
