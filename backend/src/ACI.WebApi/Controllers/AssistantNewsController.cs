using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>
/// What changed for somebody since they last looked, for Claude (IAssistantNews). In no module: every part of
/// the answer follows its own.
/// </summary>
[ApiController]
[Route("api/assistant/look")]
[Authorize]
[WorkspaceRequired]
[Produces("application/json")]
public class AssistantNewsController : ControllerBase
{
    private readonly IAssistantNews _news;
    private readonly ICurrentUserService _user;

    public AssistantNewsController(IAssistantNews news, ICurrentUserService user)
    {
        _news = news;
        _user = user;
    }

    /// <summary>What is new since a day or a moment, at most 31 days back: how many of each sort, and the most important ones.</summary>
    [HttpPost("news")]
    public async Task<ActionResult<NewsAnswer>> News([FromBody] NewsQuestion question, CancellationToken ct)
    {
        if (_user.UserId is not Guid userId || _user.CurrentOrganizationId is not Guid org) return Unauthorized();
        return (await _news.SinceAsync(org, userId, question, ct)).ToLookResult();
    }
}
