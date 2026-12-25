using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>
/// What Claude looks up about the club (IAssistantClub): made for it, and answering a person's own session
/// the same. Changes nothing; a POST because what somebody looks for does not belong in a URL.
/// </summary>
[ApiController]
[Route("api/assistant/look")]
[Authorize]
[WorkspaceRequired]
[InModule(WorkspaceModules.Club)]
[Produces("application/json")]
public class AssistantClubController : ControllerBase
{
    private readonly IAssistantClub _club;
    private readonly ICurrentUserService _user;

    public AssistantClubController(IAssistantClub club, ICurrentUserService user)
    {
        _club = club;
        _user = user;
    }

    /// <summary>Events and who comes, spaces and when they are free, bookings, renewals, applications, visits, circles and the club in numbers: the question's <c>what</c> says which.</summary>
    /// <response code="400">There is no such question, state, stage, space or circle (errorType unknown_choice), or a time or number that cannot be read (invalid).</response>
    /// <response code="403">Who is at risk is for those who look after members.</response>
    [HttpPost("club")]
    public async Task<ActionResult<object>> Club([FromBody] ClubQuestion question, CancellationToken ct)
    {
        if (_user.UserId is not Guid userId || _user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _club.LookAsync(org, userId, question, ct)).ToLookResult();
    }
}

internal static class LookResults
{
    /// <summary>A refusal carries what Claude's side acts on (errorType) and shows (message), as our other systems give them.</summary>
    public static ActionResult<T> ToLookResult<T>(this Result<T> result)
    {
        if (result.IsSuccess) return new OkObjectResult(result.Value);
        var refusal = result.Error.ToProblemResult();
        var problem = (ProblemDetails)refusal.Value!;
        problem.Extensions["message"] = result.Error.Description;
        // The code of a look-up's own refusal (DomainErrors.AssistantLook) is one; for a page's service the status says which.
        var errorType = !result.Error.Code.Contains('.') ? result.Error.Code : refusal.StatusCode switch { 400 => "invalid", 404 => "not_found", _ => null };
        if (errorType != null) problem.Extensions["errorType"] = errorType;
        return refusal;
    }
}
