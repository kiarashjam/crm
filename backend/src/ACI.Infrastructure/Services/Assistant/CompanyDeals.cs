using ACI.Application.Common;
using ACI.Application.Services;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>The deals with a company, also those that name only somebody who works there: how many are open, how many were won, and for how much.</summary>
internal sealed record CompanyDeals(AssistantDealSum Open, AssistantDealSum Won)
{
    private static readonly AssistantDealSum None = new(0, new Dictionary<string, decimal>());

    /// <summary>"1 open deal (CHF 11,100), none won". That there is none is said too: it tells a client from somebody who is not one yet.</summary>
    public string InWords() => $"{(Open.Count == 0 ? "no open deal" : LookText.Count(Open.Count, "open deal", "open deals") + Money(Open))}, {(Won.Count == 0 ? "none won" : $"{Won.Count} won{Money(Won)}")}";

    private static string Money(AssistantDealSum deals) => deals.Sum.Count == 0 ? "" : $" ({string.Join(" + ", deals.Sum.Select(s => LookText.Money(s.Value, s.Key)))})";

    /// <summary>Of these companies, or of all of the workspace, as far as this person may see the deals.</summary>
    public static async Task<Func<Guid, CompanyDeals>> OfAsync(AppDbContext db, IReadOnlyCollection<Guid>? companies, Guid userId, Guid organizationId, CancellationToken ct)
    {
        var currency = await db.Organizations.AsNoTracking().Where(o => o.Id == organizationId).Select(o => o.Currency).FirstOrDefaultAsync(ct);
        var deals = db.Deals.AsNoTracking().VisibleTo(db, userId, organizationId)
            .Select(d => new { Company = d.CompanyId ?? d.Contact!.CompanyId, Won = d.IsWon ?? (d.DealStage != null && d.DealStage.IsWon ? true : d.DealStage != null && d.DealStage.IsLost ? false : null), d.Amount, d.Currency })
            .Where(d => d.Company != null && d.Won != false);
        if (companies != null) deals = deals.Where(d => companies.Contains(d.Company!.Value));
        var of = (await deals.ToListAsync(ct)).ToLookup(d => (d.Company!.Value, d.Won == true), d => (string.IsNullOrWhiteSpace(d.Currency) ? currency ?? RegionalSettings.DefaultCurrency : d.Currency.Trim().ToUpperInvariant(), d.Amount));
        AssistantDealSum These(Guid company, bool won) => of[(company, won)].ToList() is { Count: > 0 } found ? new(found.Count, AssistantWorkReads.Sum(found)) : None;
        return company => new(These(company, won: false), These(company, won: true));
    }
}
