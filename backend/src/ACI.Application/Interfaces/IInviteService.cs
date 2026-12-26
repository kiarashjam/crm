using ACI.Application.Common;
using ACI.Application.DTOs;

namespace ACI.Application.Interfaces;

public interface IInviteService
{
    Task<Result<InviteDto>> CreateInviteAsync(Guid organizationId, Guid userId, CreateInviteRequest request, CancellationToken ct = default);

    /// <summary>
    /// Re-sends the invitation email for an invite that is still pending, and refreshes its
    /// expiry. Unlike creating an invite — where a mail problem is tolerated because the
    /// invitation itself is what matters — this fails when the email cannot be sent, since
    /// sending is the entire point of the request.
    /// </summary>
    Task<Result<InviteDto>> ResendInviteAsync(Guid inviteId, Guid userId, CancellationToken ct = default);

    /// <summary>
    /// Takes an open invitation back: its link is answered from then on as one that has run out.
    /// For whoever manages the team; to anyone outside the workspace the invitation does not
    /// exist. One that has ended already stays ended, which is a success too.
    /// </summary>
    Task<Result> WithdrawInviteAsync(Guid inviteId, Guid userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<InviteDto>>> ListPendingInvitesAsync(Guid organizationId, Guid userId, CancellationToken ct = default);
    /// <summary>
    /// Accepts with the token from the invitation email. The account must use the invited
    /// address and have confirmed it. There is deliberately no accept-by-id: the id is
    /// visible to anyone the invite is listed to, the token only to the inbox.
    /// </summary>
    Task<Result<InviteDto>> AcceptInviteAsync(string token, Guid userId, CancellationToken ct = default);
    Task<Result<IReadOnlyList<InviteDto>>> ListMyPendingInvitesAsync(Guid userId, CancellationToken ct = default);
}
