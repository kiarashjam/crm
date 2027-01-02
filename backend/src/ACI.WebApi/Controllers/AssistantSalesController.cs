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

/// <summary>Hands many leads to colleagues, for Claude: only who has them, and at most 200 at once (IAssistantLeadOwners).</summary>
[ApiController]
[Route("api/assistant/leads")]
[Authorize]
[Produces("application/json")]
[InModule(WorkspaceModules.Sales)]
[WorkspaceRequired]
public class AssistantLeadsController : ControllerBase
{
    private readonly IAssistantLeadOwners _owners;
    private readonly ICurrentUserService _currentUser;

    public AssistantLeadsController(IAssistantLeadOwners owners, ICurrentUserService currentUser)
    {
        _owners = owners;
        _currentUser = currentUser;
    }

    /// <summary>Says for each colleague which leads go to them. The answer says who had them, which gives them back when it is asked for.</summary>
    [HttpPost("owners")]
    [Requires(MemberPermissions.EditRecords)]
    public async Task<ActionResult<AssistantLeadOwnersAnswer>> Owners([FromBody] AssistantLeadOwnersChange change, CancellationToken ct) =>
        (await _owners.ChangeAsync(_currentUser.UserId!.Value, _currentUser.CurrentOrganizationId!.Value, change, ct)).ToActionResult();
}
