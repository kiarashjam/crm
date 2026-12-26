using ACI.Domain.Entities;

namespace ACI.Application.Interfaces;

public interface IInviteRepository
{
    Task<Invite?> GetByTokenHashAsync(string tokenHash, CancellationToken ct = default);
    Task<Invite?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<IReadOnlyList<Invite>> ListPendingByOrganizationIdAsync(Guid organizationId, CancellationToken ct = default);
    Task<IReadOnlyList<Invite>> ListPendingByEmailAsync(string email, CancellationToken ct = default);
    /// <summary>
    /// Saves an invitation that has been sent. The newest one to an address is the one that
    /// counts: the others open to it in the same workspace end with this save.
    /// </summary>
    Task<Invite> AddAsync(Invite invite, CancellationToken ct = default);
    /// <summary>Saves an invitation that has been sent again, which ends the others as a new one does.</summary>
    Task UpdateAsync(Invite invite, CancellationToken ct = default);
    /// <summary>Ends the open invitations to this address in this workspace: their links are answered as ones that have run out.</summary>
    Task EndAsync(Guid organizationId, string email, CancellationToken ct = default);
    /// <summary>
    /// Atomically claims a pending invite for the given user. Returns true if the row was claimed,
    /// false if the invite was already accepted (loser of the race), has ended or no longer exists.
    /// </summary>
    Task<bool> TryClaimAsync(Guid inviteId, Guid acceptingUserId, CancellationToken ct = default);
}
