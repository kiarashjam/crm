using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Repositories;

public sealed class InviteRepository : IInviteRepository
{
    private readonly AppDbContext _db;

    public InviteRepository(AppDbContext db) => _db = db;

    public async Task<Invite?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default) =>
        await _db.Invites
            .Include(i => i.Organization)
            .FirstOrDefaultAsync(i => i.TokenHash == tokenHash, ct);

    public async Task<Invite?> GetByIdAsync(Guid id, CancellationToken ct = default) =>
        await _db.Invites.Include(i => i.Organization).FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<IReadOnlyList<Invite>> ListPendingByOrganizationIdAsync(Guid organizationId, CancellationToken ct = default) =>
        await _db.Invites
            .Where(i => i.OrganizationId == organizationId && i.AcceptedByUserId == null && i.ExpiresAtUtc > DateTime.UtcNow)
            .OrderByDescending(i => i.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Invite>> ListPendingByEmailAsync(string email, CancellationToken ct = default) =>
        await _db.Invites
            .Include(i => i.Organization)
            .Where(i => i.Email == email && i.AcceptedByUserId == null && i.ExpiresAtUtc > DateTime.UtcNow)
            .OrderByDescending(i => i.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task<Invite> AddAsync(Invite invite, CancellationToken ct = default)
    {
        await _db.EndInvitesAsync(invite.OrganizationId, invite.Email, ct);
        _db.Invites.Add(invite);
        await _db.SaveChangesAsync(ct);
        return invite;
    }

    public async Task UpdateAsync(Invite invite, CancellationToken ct = default)
    {
        await _db.EndInvitesAsync(invite.OrganizationId, invite.Email, ct, except: invite.Id);
        _db.Invites.Update(invite);
        await _db.SaveChangesAsync(ct);
    }

    public async Task EndAsync(Guid organizationId, string email, CancellationToken ct = default)
    {
        await _db.EndInvitesAsync(organizationId, email, ct);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<bool> TryClaimAsync(Guid inviteId, Guid acceptingUserId, CancellationToken ct = default)
    {
        var rows = await _db.Invites
            .Where(i => i.Id == inviteId && i.AcceptedByUserId == null && i.ExpiresAtUtc > DateTime.UtcNow)
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.AcceptedByUserId, acceptingUserId)
                .SetProperty(i => i.AcceptedAtUtc, DateTime.UtcNow), ct);
        return rows == 1;
    }
}

/// <summary>How an invitation ends before its time.</summary>
internal static class InviteEnds
{
    /// <summary>
    /// Ends the open invitations to <paramref name="email"/> in the workspace, with the save that
    /// follows. The rows stay: their time is over from now on, so the lists leave them out and
    /// their links are answered as ones that have run out.
    /// </summary>
    /// <remarks>
    /// Read and compared here rather than in the database: addresses are the same as when one is
    /// accepted (InviteService.AcceptInviteAsync), and a workspace has only a few invitations open.
    /// </remarks>
    public static async Task EndInvitesAsync(this AppDbContext db, Guid organizationId, string email, CancellationToken ct, Guid? except = null)
    {
        var now = DateTime.UtcNow;
        var open = await db.Invites
            .Where(i => i.OrganizationId == organizationId && i.Id != except && i.AcceptedByUserId == null && i.ExpiresAtUtc > now)
            .ToListAsync(ct);
        foreach (var invite in open.Where(i => string.Equals(i.Email.Trim(), email.Trim(), StringComparison.OrdinalIgnoreCase)))
            invite.ExpiresAtUtc = now;
    }
}
