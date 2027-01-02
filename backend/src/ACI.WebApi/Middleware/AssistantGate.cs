using ACI.Application.Common;
using ACI.Application.Configuration;
using ACI.Application.Interfaces;
using ACI.Infrastructure.Services.SignIn;
using ACI.WebApi.Extensions;
using Microsoft.Extensions.Options;

namespace ACI.WebApi.Middleware;

/// <summary>
/// The one check for every request that carries a session of Claude's (AssistantSession): only the
/// addresses on <see cref="AssistantAddresses"/>, only while the connection stands, and only in the
/// workspace it was allowed for. It can only take away: the person's role, the workspace's modules
/// and its single sign-on rule are checked after it, as for the person themselves.
/// </summary>
/// <remarks>
/// Must follow <see cref="OrganizationAccessMiddleware"/>, which drops a workspace the caller does
/// not belong to and lets the request go on in their personal one. For Claude that would be a
/// record written in the wrong place with a 200. So the header it sends does not count: the
/// workspace is the session's, written over the header once nothing can drop it any more.
/// </remarks>
public sealed class AssistantGate
{
    private readonly RequestDelegate _next;
    private readonly ILogger<AssistantGate> _logger;

    public AssistantGate(RequestDelegate next, ILogger<AssistantGate> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, ICurrentUserService currentUser, IOptions<AssistantDoorOptions> door)
    {
        if (AssistantSession.Of(context.User) is not { } session)
        {
            await _next(context);
            return;
        }

        if (await RefusalAsync(context, currentUser.UserId ?? Guid.Empty, session, door.Value) is { } error)
        {
            // Its name in this code, not the words of the request.
            _logger.LogWarning("Refused Claude {Address} for user {UserId}: {Reason}", context.GetEndpoint()?.DisplayName, currentUser.UserId, error.Code);
            var refusal = error.ToProblemResult();
            context.Response.StatusCode = refusal.StatusCode!.Value;
            await context.Response.WriteAsJsonAsync(refusal.Value, options: null, contentType: "application/problem+json");
            return;
        }

        context.Request.Headers[OrganizationAccessMiddleware.OrganizationHeaderName] = session.OrganizationId.ToString();
        await _next(context);
    }

    // When the database does not answer, StandsAsync throws and the request ends there: refused.
    private static async Task<Error?> RefusalAsync(HttpContext context, Guid userId, AssistantSession session, AssistantDoorOptions door)
    {
        if (!door.IsOpen) return DomainErrors.AssistantDoor.NotOpen;
        var changes = door.Changes && session.Access == AssistantSession.Change;
        if (!AssistantAddresses.Allow(AssistantAddresses.Of(context), changes)) return DomainErrors.AssistantDoor.NotForAssistant;
        var stands = await context.RequestServices.GetRequiredService<AssistantConnections>().StandsAsync(userId, session, context.RequestAborted);
        return stands ? null : DomainErrors.AssistantDoor.ConnectionEnded;
    }
}
