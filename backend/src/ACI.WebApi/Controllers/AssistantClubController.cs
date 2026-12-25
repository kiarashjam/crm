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

/// <summary>Moves an application to the club one step, for Claude (IAssistantApplications).</summary>
[ApiController]
[Route("api/assistant/applications")]
[Authorize]
[WorkspaceRequired]
[InModule(WorkspaceModules.Club)]
[Requires(MemberPermissions.ClubMembers)]
[Produces("application/json")]
public class AssistantApplicationsController : ControllerBase
{
    private readonly IAssistantApplications _applications;
    private readonly ICurrentUserService _user;
    private readonly IAuditService _audit;

    public AssistantApplicationsController(IAssistantApplications applications, ICurrentUserService user, IAuditService audit)
    {
        _applications = applications;
        _user = user;
        _audit = audit;
    }

    /// <summary>Into review, onto the waiting list, to a no, or open again; a note is added to the committee's.</summary>
    /// <response code="403">Approving, which makes the member: that is done in the app.</response>
    /// <response code="409">It was approved, changed meanwhile, or cannot go there from where it stands.</response>
    [HttpPost("{id:guid}/step")]
    public async Task<ActionResult<AssistantApplicationAnswer>> Step(Guid id, [FromBody] AssistantApplicationStep step, CancellationToken ct)
    {
        var moved = await _applications.MoveAsync(_user.UserId!.Value, _user.UserName, _user.CurrentOrganizationId!.Value, id, step, ct);
        // What was noted is the committee's, and the history is read by everybody.
        if (moved.IsSuccess && AssistantSession.Of(User) != null)
            await _audit.ClaudeChangedAsync(_user, "application", id, moved.Value.Name,
                moved.Value.State == moved.Value.Was ? "Note added" : $"Moved from {moved.Value.Was.ToLowerInvariant()} to {moved.Value.State.ToLowerInvariant()}");
        return moved.ToActionResult();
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
