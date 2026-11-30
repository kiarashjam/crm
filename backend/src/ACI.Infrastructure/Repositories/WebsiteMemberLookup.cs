using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Repositories;

public sealed class WebsiteMemberLookup : IWebsiteMemberLookup
{
    private readonly AppDbContext _db;

    public WebsiteMemberLookup(AppDbContext db) => _db = db;

    private IQueryable<ClubMember> Members(Guid organizationId) =>
        _db.ClubMembers.AsNoTracking().Where(m => m.OrganizationId == organizationId && m.ErasedAtUtc == null);

    public Task<ClubMember?> WithIdAsync(Guid organizationId, Guid memberId, CancellationToken ct = default) =>
        Members(organizationId).FirstOrDefaultAsync(m => m.Id == memberId, ct);

    public async Task<IReadOnlyList<ClubMember>> WithAccountAsync(Guid organizationId, string accountId, CancellationToken ct = default)
    {
        var ids = await _db.DealOnboardings.AsNoTracking()
            .Where(o => o.OrganizationId == organizationId && o.ExternalAccountId == accountId && o.ClubMemberId != null)
            .Select(o => o.ClubMemberId!.Value)
            .Distinct()
            .ToListAsync(ct);
        if (ids.Count == 0) return Array.Empty<ClubMember>();
        return await Members(organizationId).Where(m => ids.Contains(m.Id)).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<ClubMember>> WithEmailAsync(Guid organizationId, string email, CancellationToken ct = default)
    {
        var key = email.Trim().ToLower();
        return await Members(organizationId).Where(m => m.Email.ToLower() == key).ToListAsync(ct);
    }
}
