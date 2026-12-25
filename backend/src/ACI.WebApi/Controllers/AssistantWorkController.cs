using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>What there is to do, for Claude to look through (AssistantWorkReads).</summary>
/// <remarks>
/// In no module: tasks belong to neither. The other lists are the Sales module's, and the service
/// refuses them while it is off, as its pages do.
/// </remarks>
[ApiController]
[Route("api/assistant")]
[Authorize]
[Produces("application/json")]
[WorkspaceRequired]
public class AssistantWorkController : ControllerBase
{
    private readonly IAssistantWorkReads _work;
    private readonly ICurrentUserService _currentUser;

    public AssistantWorkController(IAssistantWorkReads work, ICurrentUserService currentUser)
    {
        _work = work;
        _currentUser = currentUser;
    }

    /// <summary>Tasks, each lead's next step, meetings to answer, or contracts that are not signed yet: a page of one of them.</summary>
    [HttpPost("look/work")]
    public async Task<ActionResult<object>> Work([FromBody] AssistantToDoQuery query, CancellationToken ct) =>
        (await _work.ToDoAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, ct)).ToActionResult();
}
