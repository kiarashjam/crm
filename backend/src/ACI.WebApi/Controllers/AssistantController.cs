using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Infrastructure.Services.SignIn;
using ACI.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.RateLimiting;

namespace ACI.WebApi.Controllers;

/// <summary>
/// The door for Claude (docs/CLAUDE_CONNECTION.md): the app's page /connect-claude allows and ends
/// a person's connections here, and Claude's side trades their one-time code for a key for each
/// workspace, opens short sessions with these, and ends the connection of one it no longer needs.
/// Closed, every address refuses with not_open.
/// </summary>
/// <remarks>Not the CRM's own assistant, which is <see cref="AgentController"/>.</remarks>
[ApiController]
[Route("api/assistant")]
[Produces("application/json")]
public class AssistantController : ControllerBase
{
    /// <summary>The rate limit of the three addresses that take no session (Program.cs).</summary>
    public const string RateLimitPolicy = "assistant-door";

    private readonly AssistantConnections _connections;
    private readonly ICurrentUserService _currentUser;

    public AssistantController(AssistantConnections connections, ICurrentUserService currentUser)
    {
        _connections = connections;
        _currentUser = currentUser;
    }

    /// <summary>What the person can allow, in which of their workspaces, and what is connected now.</summary>
    [HttpGet]
    [Authorize]
    [ProducesResponseType(typeof(AssistantStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AssistantStatusDto>> Status(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return (await _connections.StatusAsync(userId, User, ct)).ToActionResult();
    }

    /// <summary>"Allow": makes a one-time code and says where to send the browser with it.</summary>
    /// <response code="403">Closed (not_open), changes not switched on (changes_off), or a sign-in too long ago (sign_in_again).</response>
    [HttpPost("allow")]
    [Authorize]
    [ProducesResponseType(typeof(AssistantAllowedDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<AssistantAllowedDto>> Allow([FromBody] AllowAssistantRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return (await _connections.AllowAsync(userId, User, request, ct)).ToActionResult();
    }

    /// <summary>"Disconnect": ends all of the person's connections, at once.</summary>
    [HttpDelete]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Disconnect(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId) return Unauthorized();
        return (await _connections.EndAllAsync(userId, ct)).ToNoContentResult();
    }

    /// <summary>Claude's side trades the one-time code for a key for each workspace.</summary>
    /// <response code="400">The code or its verifier is wrong, used or too old (invalid).</response>
    [HttpPost("connect")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType(typeof(AssistantKeyDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<AssistantKeyDto>> Connect([FromBody] ConnectAssistantRequest request, CancellationToken ct) =>
        (await _connections.ConnectAsync(request, ct)).ToActionResult();

    /// <summary>Claude's side opens a session of ten minutes with a key.</summary>
    /// <response code="401">The key is unknown or no longer good, whatever the reason (connection_ended).</response>
    [HttpPost("session")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType(typeof(AssistantSessionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AssistantSessionDto>> OpenSession([FromBody] OpenAssistantSessionRequest request, CancellationToken ct) =>
        (await _connections.OpenSessionAsync(request, ct)).ToActionResult();

    /// <summary>Claude's side ends the connection of a key it no longer needs, at once. The answer is the same for every key, also one that is unknown.</summary>
    [HttpPost("end")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicy)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> End([FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] EndAssistantConnectionRequest? request, CancellationToken ct) =>
        (await _connections.EndByKeyAsync(request, ct)).ToNoContentResult();
}
