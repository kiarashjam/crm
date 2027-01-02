using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ACI.WebApi.Controllers;

/// <summary>What there is to do, what a change would lead to, and the tags on a record, for Claude (AssistantWorkReads, AssistantEffects, AssistantTags).</summary>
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
    private readonly IAssistantTags _tags;
    private readonly ICurrentUserService _currentUser;
    private readonly IAuditService _audit;

    public AssistantWorkController(IAssistantWorkReads work, IAssistantEffects effects, IAssistantTags tags, ICurrentUserService currentUser, IAuditService audit)
    {
        _work = work;
        _effects = effects;
        _tags = tags;
        _currentUser = currentUser;
        _audit = audit;
    }

    /// <summary>Tasks, each lead's next step, meetings to answer, contracts that are not signed yet, or whom a sequence writes to: a page of one of them.</summary>
    [HttpPost("look/work")]
    public async Task<ActionResult<object>> Work([FromBody] AssistantToDoQuery query, CancellationToken ct) =>
        (await _work.ToDoAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, ct)).ToActionResult();

    /// <summary>The companies that match, a page at a time, each with whom the team knows there and the deals with it.</summary>
    [HttpPost("look/companies")]
    public async Task<ActionResult<AssistantWorkList<AssistantCompanyRow>>> Companies([FromBody] AssistantCompanyQuery query, CancellationToken ct) =>
        (await _work.CompaniesAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, ct)).ToActionResult();

    /// <summary>What a change would lead to, before it is made: the status it brings, the workspace's rules it starts, who is told. Nothing is saved.</summary>
    [HttpPost("look/effects")]
    public async Task<ActionResult<AssistantEffectsAnswer>> Effects([FromBody] AssistantEffectsQuery query, [FromServices] IOptions<JsonOptions> json, CancellationToken ct) =>
        (await _effects.OfAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, json.Value.JsonSerializerOptions, ct)).ToActionResult();

    /// <summary>Puts tags on one record and takes tags off it, by name. The others it carries stay.</summary>
    [HttpPost("tags")]
    public async Task<ActionResult<AssistantTagsAnswer>> Tags([FromBody] AssistantTagsChange change, CancellationToken ct)
    {
        var result = await _tags.ChangeAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, change, ct);
        if (result.IsSuccess && AssistantSession.Of(User) != null)
        {
            var (record, _, added, removed) = result.Value;
            foreach (var (names, done) in new[] { (added, "put on"), (removed, "taken off") })
                if (names.Count > 0) await _audit.ClaudeChangedAsync(_currentUser, record.Kind, record.Id, record.Name, $"Tags {done}: {string.Join(", ", names)}");
        }
        return result.ToActionResult();
    }
}
