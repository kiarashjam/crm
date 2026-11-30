using ACI.Domain.Entities;

namespace ACI.Application.Interfaces;

/// <summary>
/// The club's members as the workspace's website knows them: by their id here, by the website's
/// own account id from a handoff, or by email. Members who were erased are never found.
/// </summary>
public interface IWebsiteMemberLookup
{
    /// <summary>The member of the workspace with this id, or null.</summary>
    Task<ClubMember?> WithIdAsync(Guid organizationId, Guid memberId, CancellationToken ct = default);

    /// <summary>The members handed over to the website as this account (DealOnboarding.ExternalAccountId and ClubMemberId).</summary>
    Task<IReadOnlyList<ClubMember>> WithAccountAsync(Guid organizationId, string accountId, CancellationToken ct = default);

    /// <summary>The members with this email, ignoring case: none, one, or a household sharing it.</summary>
    Task<IReadOnlyList<ClubMember>> WithEmailAsync(Guid organizationId, string email, CancellationToken ct = default);
}
