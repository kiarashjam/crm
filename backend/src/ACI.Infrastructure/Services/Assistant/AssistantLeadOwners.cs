using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Services.Assistant;

/// <inheritdoc cref="IAssistantLeadOwners"/>
public sealed class AssistantLeadOwners : IAssistantLeadOwners
{
    public const int Most = 200;

    private readonly AppDbContext _db;
    private readonly ILeadOpsService _many;
    private readonly ILeadService _leads;

    public AssistantLeadOwners(AppDbContext db, ILeadOpsService many, ILeadService leads)
    {
        _db = db;
        _many = many;
        _leads = leads;
    }

    public async Task<Result<AssistantLeadOwnersAnswer>> ChangeAsync(Guid userId, Guid organizationId, AssistantLeadOwnersChange change, CancellationToken ct = default)
    {
        var groups = change.Groups ?? [];
        var ids = groups.SelectMany(g => g?.Ids ?? []).ToList();
        if (ids.Count is 0 or > Most || groups.Any(g => g is null)) return DomainErrors.AssistantDoor.Unanswerable($"Say in \"groups\" which leads go to whom: 1 to {Most} leads.");
        if (ids.Distinct().Count() < ids.Count) return DomainErrors.AssistantDoor.Unanswerable("A lead stands in \"groups\" twice. It can only go to one colleague.");
        // Before the first lead is touched.
        var colleagues = groups.Select(g => g.To).OfType<Guid>().Distinct().ToList();
        if (await _db.OrganizationMembers.CountAsync(m => m.OrganizationId == organizationId && colleagues.Contains(m.UserId), ct) < colleagues.Count)
            return DomainErrors.AssistantDoor.Unanswerable("Not everybody who is to get leads works here.");

        // One that became a customer keeps who had it.
        Task<Dictionary<Guid, Guid?>> OwnersAsync(CancellationToken stop) =>
            _db.Leads.AsNoTracking().Where(l => l.OrganizationId == organizationId && ids.Contains(l.Id) && !l.IsConverted).ToDictionaryAsync(l => l.Id, l => l.AssignedToUserId, stop);
        var before = await OwnersAsync(ct);
        foreach (var group in groups)
        {
            var theirs = (group.Ids ?? []).Where(id => before.TryGetValue(id, out var owner) && owner != group.To).ToList();
            if (theirs.Count == 0) continue;
            // From here on nothing stops half way because the caller has gone.
            if (group.To is Guid to)
            {
                var changed = await _many.BulkUpdateAsync(userId, organizationId, new BulkLeadUpdateRequest(theirs, AssignedToUserId: to), CancellationToken.None);
                if (changed.IsFailure) return changed.Error;
            }
            else
            {
                foreach (var id in theirs) await _leads.AssignAsync(id, userId, organizationId, null, CancellationToken.None);
            }
        }

        var after = await OwnersAsync(CancellationToken.None);
        bool Has(Guid id, Guid? owner) => after.TryGetValue(id, out var now) && now == owner;
        var done = groups.SelectMany(g => (g.Ids ?? []).Where(id => Has(id, g.To) && before.TryGetValue(id, out var owner) && owner != g.To)).ToList();
        return new AssistantLeadOwnersAnswer(done.Count, groups.SelectMany(g => (g.Ids ?? []).Where(id => !Has(id, g.To))).ToList(),
            done.GroupBy(id => before[id]).Select(g => new AssistantLeadsOf(g.Key, g.ToList())).ToList());
    }
}
