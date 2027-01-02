using System.Security.Claims;

namespace ACI.Application.Common;

/// <summary>
/// A session Claude's side opened as a person (AssistantConnections): an ordinary session token
/// that also names the connection it came from, the one workspace it works in, and whether it
/// may change anything. AssistantGate checks these on every request.
/// </summary>
public sealed record AssistantSession(Guid ConnectionId, Guid OrganizationId, string Access)
{
    public const string Read = "read";
    public const string Change = "change";

    private const string AccessClaim = "assistant";
    private const string ConnectionClaim = "assistant_connection";
    private const string OrganizationClaim = "assistant_organization";

    public IEnumerable<Claim> Claims() =>
    [
        new(AccessClaim, Access),
        new(ConnectionClaim, ConnectionId.ToString()),
        new(OrganizationClaim, OrganizationId.ToString()),
    ];

    /// <summary>
    /// The session in <paramref name="principal"/>; null for a person signed in themselves. An id
    /// that cannot be read becomes the empty one, which no connection has, so such a session is
    /// refused rather than taken for a person's.
    /// </summary>
    public static AssistantSession? Of(ClaimsPrincipal? principal)
    {
        if (principal?.FindFirst(AccessClaim)?.Value is not { } access) return null;
        _ = Guid.TryParse(principal.FindFirst(ConnectionClaim)?.Value, out var connection);
        _ = Guid.TryParse(principal.FindFirst(OrganizationClaim)?.Value, out var organization);
        return new AssistantSession(connection, organization, access);
    }
}
