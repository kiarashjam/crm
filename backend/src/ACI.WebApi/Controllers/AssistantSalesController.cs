using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>
/// The team's deals and leads, for Claude to look through and add up (AssistantWorkReads).
/// </summary>
/// <remarks>These only read. They are POST because of all they can be asked, and to keep names out of the logs' addresses.</remarks>
[ApiController]
[Route("api/assistant/look")]
[Authorize]
[Produces("application/json")]
[InModule(WorkspaceModules.Sales)]
[WorkspaceRequired]
public class AssistantSalesController : ControllerBase
{
    private readonly IAssistantWorkReads _work;
    private readonly ICurrentUserService _currentUser;

    public AssistantSalesController(IAssistantWorkReads work, ICurrentUserService currentUser)
    {
        _work = work;
        _currentUser = currentUser;
    }

    /// <summary>The deals the caller may see that match, a page at a time, with the sum of all of them.</summary>
    [HttpPost("deals")]
    public async Task<ActionResult<AssistantWorkList<AssistantDealRow>>> Deals([FromBody] AssistantDealQuery query, CancellationToken ct) =>
        (await _work.DealsAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, ct)).ToActionResult();

    /// <summary>The same for the leads. "waitingOnly" leaves those nobody has answered yet.</summary>
    [HttpPost("leads")]
    public async Task<ActionResult<AssistantWorkList<AssistantLeadRow>>> Leads([FromBody] AssistantLeadQuery query, CancellationToken ct) =>
        (await _work.LeadsAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, query, ct)).ToActionResult();
}
