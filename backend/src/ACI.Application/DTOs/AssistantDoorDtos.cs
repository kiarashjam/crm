namespace ACI.Application.DTOs;

// The door for Claude (AssistantController). The field names are a contract shared with Claude's
// side and the company's other systems, so nothing here is renamed on its own. What arrives is
// checked by AssistantConnections rather than by attributes: a refusal must carry an errorType.

/// <summary>What /connect-claude shows the person.</summary>
/// <param name="Open">Always true: while the door is closed the answer is a refusal (not_open).</param>
/// <param name="Changes">Whether they may also allow changes.</param>
/// <param name="CancelTo">Where "Cancel" sends the browser.</param>
/// <param name="Connections">Their connections that still work.</param>
/// <param name="Places">Their workspaces, and which of them let Claude in.</param>
/// <param name="SignInAgain">Whether they signed in too long ago to allow a connection.</param>
/// <param name="MayOpen">Whether they run the platform. Only then may they open a workspace to Claude.</param>
public record AssistantStatusDto(
    bool Open,
    bool Changes,
    string CancelTo,
    AssistantAccountDto Account,
    IReadOnlyList<AssistantConnectionDto> Connections,
    IReadOnlyList<AssistantPlaceDto> Places,
    bool SignInAgain,
    bool MayOpen);

public record AssistantAccountDto(Guid Id, string Email, string Name);

/// <param name="Place">The workspace's name.</param>
public record AssistantConnectionDto(string Access, string Place, DateTime Since, DateTime? LastUsed, DateTime Until);

/// <param name="Owner">The address of whose it is. Two workspaces can have the same name, and anybody can add somebody to theirs.</param>
/// <param name="SsoSignInNeeded">It lets Claude in, but wants a sign-in with Google or Microsoft, and this one was another.</param>
public record AssistantPlaceDto(Guid Id, string Name, bool Open, string Owner, bool SsoSignInNeeded = false);

/// <param name="Challenge">The one from the page's address: base64url(SHA-256(verifier)).</param>
/// <param name="Access">"read" or "change".</param>
/// <param name="Places">The ids of the workspaces they ticked: somebody can belong to several.</param>
public record AllowAssistantRequest(string? Challenge, string? Access, IReadOnlyList<string>? Places);

public record AssistantAllowedDto(string ContinueTo);

public record ConnectAssistantRequest(string? Code, string? Verifier);

/// <param name="Keys">One for each workspace that was ticked, so that each can end by itself.</param>
public record AssistantKeyDto(string Access, AssistantAccountDto Account, IReadOnlyList<AssistantPlaceKeyDto> Keys);

public record AssistantPlaceKeyDto(string Key, AssistantKeyPlaceDto Place);

/// <param name="Name">What Claude's side calls it when it talks to the person.</param>
public record AssistantKeyPlaceDto(Guid Id, string Name);

public record OpenAssistantSessionRequest(string? Key, string? Access);

/// <param name="Account">Whose it is, with their name and address of today.</param>
/// <param name="Places">Every workspace the person belongs to now, so that Claude can say where it did not look.</param>
public record AssistantSessionDto(string Token, DateTime ExpiresAt, AssistantAccountDto Account, IReadOnlyList<AssistantOwnPlaceDto> Places);

/// <param name="Open">Whether it lets Claude in.</param>
public record AssistantOwnPlaceDto(Guid Id, string Name, bool Open);

public record EndAssistantConnectionRequest(string? Key);

/// <summary>The workspace's switch "Claude for the team".</summary>
public record SetClaudeForTeamRequest(bool On);
