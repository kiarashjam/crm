using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>
/// The clubs within the club (IClubCircles): members who share an interest, one circle per
/// option of a member multiselect field, and the events held for each. Read by anyone in the
/// club, a read-only role included, as the Members list is; it changes nothing.
/// </summary>
[ApiController]
[Route("api/circles")]
[Authorize]
[WorkspaceRequired]
[Produces("application/json")]
[Requires(MemberPermissions.ClubMembers, WritesOnly = true)]
[InModule(WorkspaceModules.Club)]
public class CirclesController : ControllerBase
{
    private readonly IClubCircles _circles;
    private readonly ICurrentUserService _user;

    public CirclesController(IClubCircles circles, ICurrentUserService user)
    {
        _circles = circles;
        _user = user;
    }

    /// <summary>
    /// Every circle of the field ("interests" unless <paramref name="field"/> names another member
    /// multiselect), largest first, and how many current members have no option of it yet.
    /// </summary>
    [HttpGet]
    public async Task<ActionResult<CirclesDto>> List([FromQuery] string? field, CancellationToken ct)
    {
        if (_user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _circles.ListAsync(org, field, ct)).ToActionResult();
    }

    /// <summary>One circle (the field's option <paramref name="option"/>): its members and the events held for it.</summary>
    /// <response code="404">The field has no such option, or the workspace no such field.</response>
    [HttpGet("detail")]
    public async Task<ActionResult<CircleDetailDto>> Detail([FromQuery] string? option, [FromQuery] string? field, CancellationToken ct)
    {
        if (_user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _circles.DetailAsync(org, field, option, ct)).ToActionResult();
    }
}
