namespace ACI.Domain.Entities;

/// <summary>
/// One person letting Claude use one workspace as them, for ninety days at most: made when they
/// press "Allow" on /connect-claude, and checked again on every request Claude makes.
/// </summary>
/// <remarks>Claude, the app outside; not the CRM's own assistant (<see cref="AssistantSettings"/>).</remarks>
public class AssistantConnection : Common.BaseEntity
{
    public Guid UserId { get; set; }
    public Guid OrganizationId { get; set; }

    /// <summary>"read", or "change" when they allowed changes too (AssistantSession).</summary>
    public string Access { get; set; } = string.Empty;

    /// <summary>
    /// How they had signed in when they allowed it (SignInMethods). Claude's sessions carry it on,
    /// so a workspace that requires single sign-on treats them as it would treat the person.
    /// </summary>
    public string SignInMethod { get; set; } = string.Empty;

    /// <summary>Their security stamp then. A new password replaces the stamp, which ends the connection.</summary>
    public string SecurityStamp { get; set; } = string.Empty;

    /// <summary>
    /// Which Jwt:SecretKey signed the sessions then (ITokenService.SecretId). An owner who replaces
    /// it after a leak signs everybody out, and ends every connection too.
    /// </summary>
    public string SecretId { get; set; } = string.Empty;

    /// <summary>SHA-256 (hex) of the key Claude's side holds; the key itself is never kept.</summary>
    public string KeyHash { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastUsedAtUtc { get; set; }
    public DateTime UntilUtc { get; set; }

    /// <summary>When the person or Claude's side disconnected it, or their workspace stopped letting it in.</summary>
    public DateTime? EndedAtUtc { get; set; }

    public User User { get; set; } = null!;
    public Organization Organization { get; set; } = null!;
}
