using ACI.Application.Common;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>
/// What Claude looks up to find a record, open it and name things as the workspace does. A
/// person's own session may ask too, and is told the same.
/// </summary>
/// <remarks>
/// Nothing here changes anything. Every answer holds what this person sees in the app less what
/// is closed to Claude. Of a module that is off nothing is found or named, and whoever asks for one
/// of its kinds (<see cref="LookKinds"/>) is told that it is off.
/// </remarks>
[ApiController]
[Route("api/assistant/look")]
[Authorize]
[WorkspaceRequired]
[Produces("application/json")]
public class AssistantFindController : ControllerBase
{
    private readonly IAssistantRecords _records;
    private readonly IAssistantWorkspace _workspace;
    private readonly IAssistantSearch _search;
    private readonly IAssistantHistory _history;
    private readonly IAssistantKnown _known;
    private readonly ICurrentUserService _user;

    public AssistantFindController(
        IAssistantRecords records, IAssistantWorkspace workspace, IAssistantSearch search, IAssistantHistory history, IAssistantKnown known, ICurrentUserService user)
    {
        _records = records;
        _workspace = workspace;
        _search = search;
        _history = history;
        _known = known;
        _user = user;
    }

    private (Guid UserId, Guid Org) Asker => (_user.UserId!.Value, _user.CurrentOrganizationId!.Value);

    /// <summary>One record of any kind, with what belongs to it and what happened to it.</summary>
    /// <response code="400">There is no such kind (errorType unknown_choice).</response>
    /// <response code="403">The kind belongs to a module that is off (errorCode Module.Off).</response>
    /// <response code="404">Not there, or not one this person may see: the same answer (errorType not_found).</response>
    [HttpGet("record/{kind}/{id:guid}")]
    public async Task<ActionResult<LookRecordDto>> Record(string kind, Guid id, CancellationToken ct)
    {
        if (!LookKinds.All.Contains(kind)) return Refusal(DomainErrors.AssistantFind.UnknownChoice("kind", kind, LookKinds.All));
        return Answer(await _records.OpenAsync(kind, id, Asker.UserId, Asker.Org, ct));
    }

    /// <summary>The colleagues work can be given to.</summary>
    [HttpGet("people")]
    public async Task<IActionResult> People(CancellationToken ct) => Ok(new { items = await _workspace.PeopleAsync(Asker.Org, ct) });

    /// <summary>The workspace's own words: statuses, sources, reasons, tracker steps, pipelines, tags, tiers, currencies and spaces.</summary>
    [HttpGet("choices")]
    public async Task<ActionResult<LookChoicesDto>> Choices(CancellationToken ct) => await _workspace.ChoicesAsync(Asker.UserId, Asker.Org, ct);

    /// <summary>Finds records of any kind by what somebody said, also when a name is spelt the way it sounds.</summary>
    /// <response code="400">There is no such kind (errorType unknown_choice), or no words to look for (invalid).</response>
    [HttpPost("search")]
    public async Task<ActionResult<LookFoundDto>> Search([FromBody] LookSearchQuery query, CancellationToken ct) =>
        Answer(await _search.FindAsync(query, Asker.UserId, Asker.Org, ct));

    /// <summary>Whom of a list from somewhere else this workspace knows: by e-mail or phone, or somebody of the same name.</summary>
    /// <response code="400">There is no such kind (errorType unknown_choice), or nobody or too many to look for (invalid).</response>
    [HttpPost("known")]
    public async Task<ActionResult<LookKnownDto>> Known([FromBody] LookKnownQuery query, CancellationToken ct) =>
        Answer(await _known.KnownAsync(query, Asker.UserId, Asker.Org, ct));

    /// <summary>What the team did, and what customers answered: a page of it, newest first.</summary>
    /// <response code="400">A filter names something there is not (errorType unknown_choice), or cannot be read (invalid).</response>
    /// <response code="403">It asks for leads or deals, and the Sales module is off (errorCode Module.Off).</response>
    /// <response code="404">The record is not there, or not one this person may see (errorType not_found).</response>
    [HttpPost("activity")]
    public async Task<ActionResult<LookListDto<LookHistoryDto>>> Activity([FromBody] LookActivityQuery query, CancellationToken ct) =>
        Answer(await _history.ActivityAsync(query, Asker.UserId, Asker.Org, ct));

    /// <summary>Who changed what on leads, deals, contacts, companies and tasks: a page of it, newest first.</summary>
    /// <response code="400">As for activity.</response>
    /// <response code="403">As for activity.</response>
    /// <response code="404">As for activity.</response>
    [HttpPost("changes")]
    public async Task<ActionResult<LookListDto<LookChangeDto>>> Changes([FromBody] LookChangesQuery query, CancellationToken ct) =>
        Answer(await _history.ChangesAsync(query, Asker.UserId, Asker.Org, ct));

    private ActionResult<T> Answer<T>(Result<T> result) => result.IsSuccess ? result.Value : Refusal(result.Error);

    /// <summary>A refusal carries what Claude's side acts on (errorType) and passes on (message).</summary>
    private static ObjectResult Refusal(Error error)
    {
        if (error.Code == DomainErrors.Modules.OffCode) return error.ToProblemResult(); // as everywhere else in the app
        var status = error == DomainErrors.AssistantFind.NotFound ? StatusCodes.Status404NotFound : StatusCodes.Status400BadRequest;
        return new ObjectResult(new ProblemDetails
        {
            Status = status,
            Detail = error.Description,
            Extensions = { ["errorType"] = error.Code, ["message"] = error.Description },
        }) { StatusCode = status };
    }
}
