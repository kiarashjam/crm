namespace ACI.Application.Configuration;

/// <summary>
/// Whether people may use the CRM from Claude with their own account (docs/CLAUDE_CONNECTION.md), from two
/// plain settings that the company's other systems name the same: ASSISTANT_HUB_URL and
/// ASSISTANT_CHANGES. Unset, the door is closed.
/// </summary>
/// <remarks>Not <see cref="AssistantOptions"/>, which is the CRM's own assistant.</remarks>
public sealed class AssistantDoorOptions
{
    /// <summary>
    /// The one address the browser is sent back to: https and no path. Anything else counts as
    /// closed, so a typing mistake never sends a code to the wrong place.
    /// </summary>
    public string? HubUrl { get; set; }

    /// <summary>Whether people may also allow changes; without it Claude only looks things up.</summary>
    public bool Changes { get; set; }

    /// <summary>Where the browser goes back to after "Allow" or "Cancel"; null while the door is closed.</summary>
    public string? BackUrl =>
        Uri.TryCreate(HubUrl?.Trim(), UriKind.Absolute, out var url)
        && url.Scheme == Uri.UriSchemeHttps && url.PathAndQuery == "/" && url.Fragment == "" && url.UserInfo == ""
            ? $"{url.GetLeftPart(UriPartial.Authority)}/connect/back/crm"
            : null;

    public bool IsOpen => BackUrl != null;
}
