using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>
/// What Claude looks up about the time that has passed: what changed for somebody since they last looked
/// (IAssistantNews), the figures of the recap email and what one colleague did (IAssistantFigures). In no module:
/// every part of an answer follows its own.
/// </summary>
[ApiController]
[Route("api/assistant/look")]
[Authorize]
[WorkspaceRequired]
[Produces("application/json")]
public class AssistantNewsController : ControllerBase
{
    private readonly IAssistantNews _news;
    private readonly IAssistantFigures _figures;
    private readonly ICurrentUserService _user;

    public AssistantNewsController(IAssistantNews news, IAssistantFigures figures, ICurrentUserService user)
    {
        _news = news;
        _figures = figures;
        _user = user;
    }

    /// <summary>What is new since a day or a moment, at most 31 days back, or between two: how many of each sort, and the most important ones.</summary>
    [HttpPost("news")]
    public async Task<ActionResult<NewsAnswer>> News([FromBody] NewsQuestion question, CancellationToken ct)
    {
        if (_user.UserId is not Guid userId || _user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _news.SinceAsync(org, userId, question, ct)).ToLookResult();
    }

    /// <summary>The figures of a day, a week or a month beside those before it: the recap email's, for those who may receive it.</summary>
    [HttpPost("recap")]
    [Requires(MemberPermissions.SeeAllDeals, What = "see the recap, which holds the whole team's figures")]
    public async Task<ActionResult<RecapLook>> Recap([FromBody] RecapQuestion question, CancellationToken ct)
    {
        if (_user.UserId is not Guid userId || _user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _figures.RecapAsync(org, userId, question, ct)).ToLookResult();
    }

    /// <summary>What one colleague did between two days: calls, meetings, e-mails, notes, tasks, leads and deals, each with its newest ones.</summary>
    [HttpPost("colleague")]
    public async Task<ActionResult<ColleagueLook>> Colleague([FromBody] ColleagueQuestion question, CancellationToken ct)
    {
        if (_user.UserId is not Guid userId || _user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _figures.ColleagueAsync(org, userId, question, ct)).ToLookResult();
    }
}

/// <summary>Why leads and deals were lost (IAssistantFigures), for Claude.</summary>
[ApiController]
[Route("api/assistant/look/reasons")]
[Authorize]
[WorkspaceRequired]
[InModule(WorkspaceModules.Sales)]
[Produces("application/json")]
public class AssistantReasonsController : ControllerBase
{
    private readonly IAssistantFigures _figures;
    private readonly ICurrentUserService _user;

    public AssistantReasonsController(IAssistantFigures figures, ICurrentUserService user)
    {
        _figures = figures;
        _user = user;
    }

    [HttpPost]
    public async Task<ActionResult<LossReasons>> Reasons([FromBody] ReasonsQuestion question, CancellationToken ct)
    {
        if (_user.UserId is not Guid userId || _user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _figures.ReasonsAsync(org, userId, question, ct)).ToLookResult();
    }
}
