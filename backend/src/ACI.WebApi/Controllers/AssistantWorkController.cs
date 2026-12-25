using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ACI.WebApi.Controllers;

/// <summary>What there is to do, and what a change would lead to, for Claude (AssistantWorkReads, AssistantEffects).</summary>
/// <remarks>
/// In no module: tasks belong to neither. What belongs to Sales or to the club is refused by the
/// services while that module is off, as its pages are.
/// </remarks>
[ApiController]
[Route("api/assistant")]
[Authorize]
[Produces("application/json")]
[WorkspaceRequired]
public class AssistantWorkController : ControllerBase
{
    private readonly IAssistantWorkReads _work;
    private readonly IAssistantEffects _effects;
    private readonly ICurrentUserService _currentUser;

    public AssistantWorkController(IAssistantWorkReads work, IAssistantEffects effects, ICurrentUserService currentUser)
    {
        _work = work;
        _effects = effects;
        _currentUser = currentUser;
    }

    /// <summary>Tasks, each lead's next step, meetings to answer, contracts that are not signed yet, or whom a sequence writes to: a page of one of them.</summary>
    [HttpPost("look/work")]
    public async Task<ActionResult<object>> Work([FromBody] AssistantToDoQuery query, CancellationToken ct) =>
        (await _work.ToDoAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, ct)).ToActionResult();

    /// <summary>What a change would lead to, before it is made: the status it brings, the workspace's rules it starts, who is told. Nothing is saved.</summary>
    [HttpPost("look/effects")]
    public async Task<ActionResult<AssistantEffectsAnswer>> Effects([FromBody] AssistantEffectsQuery query, [FromServices] IOptions<JsonOptions> json, CancellationToken ct) =>
        (await _effects.OfAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, json.Value.JsonSerializerOptions, ct)).ToActionResult();
}
