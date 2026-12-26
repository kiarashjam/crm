using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ACI.WebApi.Controllers;

/// <summary>
/// Manages organization invitations.
/// </summary>
/// <remarks>
/// Invites allow organization members to invite others to join.
/// Invited users accept with the token from the invitation email, from an account
/// that uses the invited address and has confirmed it.
/// </remarks>
[ApiController]
[Route("api/[controller]")]
[Authorize]
[Produces("application/json")]
public class InvitesController : ControllerBase
{
    private readonly IInviteService _inviteService;
    private readonly ICurrentUserService _currentUser;

    public InvitesController(IInviteService inviteService, ICurrentUserService currentUser)
    {
        _inviteService = inviteService;
        _currentUser = currentUser;
    }

    /// <summary>
    /// Lists pending invites for the current user.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>List of pending invites.</returns>
    /// <response code="200">Returns the list of pending invites.</response>
    /// <response code="401">User is not authenticated.</response>
    [HttpGet("pending")]
    [ProducesResponseType(typeof(IReadOnlyList<InviteDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<InviteDto>>> ListMyPending(CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var result = await _inviteService.ListMyPendingInvitesAsync(userId.Value, ct);
        return result.ToActionResult();
    }

    /// <summary>
    /// Accepts an invite using its token.
    /// </summary>
    /// <param name="request">Request containing the invite token.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The accepted invite details.</returns>
    /// <response code="200">Invite accepted successfully.</response>
    /// <response code="400">Invalid or expired token, or email mismatch.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="403">The account has not confirmed its email address yet.</response>
    [HttpPost("accept")]
    [ProducesResponseType(typeof(InviteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<InviteDto>> Accept([FromBody] AcceptInviteRequest request, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var result = await _inviteService.AcceptInviteAsync(request.Token, userId.Value, ct);
        return result.ToActionResult();
    }

    /// <summary>
    /// Lists pending invites for an organization.
    /// </summary>
    /// <param name="organizationId">The organization ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>List of pending invites for the organization.</returns>
    /// <response code="200">Returns the list of pending invites.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="403">User is not the organization owner.</response>
    [HttpGet("organization/{organizationId:guid}")]
    [ActsForRouteOrganization("organizationId")]
    [ProducesResponseType(typeof(IReadOnlyList<InviteDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<InviteDto>>> ListPending(Guid organizationId, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var result = await _inviteService.ListPendingInvitesAsync(organizationId, userId.Value, ct);
        return result.ToActionResult();
    }

    /// <summary>
    /// Creates a new invite to an organization.
    /// </summary>
    /// <remarks>
    /// Users can only invite to organizations they are members of.
    /// </remarks>
    /// <param name="organizationId">The organization ID.</param>
    /// <param name="request">Invite creation request with email and optional role.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The created invite.</returns>
    /// <response code="200">Invite created successfully.</response>
    /// <response code="400">Not allowed or invalid (e.g., already a member).</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="403">User is not the organization owner.</response>
    [HttpPost("{organizationId:guid}")]
    [ActsForRouteOrganization("organizationId")]
    [EnableRateLimiting("invite-email")]
    [ProducesResponseType(typeof(InviteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<InviteDto>> Create(Guid organizationId, [FromBody] CreateInviteRequest request, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var result = await _inviteService.CreateInviteAsync(organizationId, userId.Value, request, ct);
        return result.ToActionResult();
    }

    /// <summary>
    /// Re-sends the invitation email for a pending invite and refreshes its 7-day expiry.
    /// </summary>
    /// <remarks>
    /// Only a member who manages the team (the owner and managers by default) can resend. Unlike creating an invite,
    /// this fails when the email cannot be sent — so an unconfigured mail server is
    /// reported rather than silently ignored.
    /// </remarks>
    /// <param name="inviteId">The pending invite to re-send.</param>
    /// <param name="invites">Finds the invite's workspace, which may require single sign-on of the caller.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The invite, with its refreshed expiry.</returns>
    /// <response code="200">Invitation e-mailed again.</response>
    /// <response code="400">Already accepted, or the email could not be sent.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="403">The caller's role does not let them manage the team.</response>
    /// <response code="404">Invite not found.</response>
    [HttpPost("{inviteId:guid}/resend")]
    [EnableRateLimiting("invite-email")]
    [ProducesResponseType(typeof(InviteDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<InviteDto>> Resend(Guid inviteId, [FromServices] IInviteRepository invites, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        if (await SsoGate.RefusalAsync(HttpContext, (await invites.GetByIdAsync(inviteId, ct))?.OrganizationId, ct) is { } refusal)
            return (ActionResult)refusal;
        var result = await _inviteService.ResendInviteAsync(inviteId, userId.Value, ct);
        return result.ToActionResult();
    }

    /// <summary>
    /// Takes a pending invite back: the link in its email stops working, as one that has expired.
    /// </summary>
    /// <remarks>
    /// Only a member who manages the team (the owner and managers by default) can take one back.
    /// The same address can be invited again.
    /// </remarks>
    /// <param name="inviteId">The pending invite to take back.</param>
    /// <param name="invites">Finds the invite's workspace, which may require single sign-on of the caller.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <response code="204">The invite has ended, now or before.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="403">The caller's role does not let them manage the team.</response>
    /// <response code="404">Invite not found in a workspace of the caller's.</response>
    /// <response code="409">Already accepted.</response>
    [HttpDelete("{inviteId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult> Withdraw(Guid inviteId, [FromServices] IInviteRepository invites, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        if (await SsoGate.RefusalAsync(HttpContext, (await invites.GetByIdAsync(inviteId, ct))?.OrganizationId, ct) is { } refusal)
            return (ActionResult)refusal;
        var result = await _inviteService.WithdrawInviteAsync(inviteId, userId.Value, ct);
        return result.ToNoContentResult();
    }
}
