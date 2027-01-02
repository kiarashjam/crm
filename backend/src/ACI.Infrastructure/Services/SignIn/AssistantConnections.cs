using System.IdentityModel.Tokens.Jwt;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using ACI.Application.Common;
using ACI.Application.Configuration;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ACI.Infrastructure.Services.SignIn;

/// <summary>
/// The door for Claude (docs/CLAUDE_CONNECTION.md): a person allows it on /connect-claude, for
/// themselves and the workspaces they tick. Claude's side gets a one-time code through their
/// browser, trades it for a key for each workspace, and opens sessions of ten minutes with a key.
/// </summary>
/// <remarks>
/// One connection is one person in one workspace, with a key of its own: leaving one workspace, or
/// one that closes, ends nothing in the others. A person has connections in several workspaces and
/// Claude's side names none, so every read here ignores the workspace filter and says whose
/// connection it wants instead.
/// </remarks>
public sealed class AssistantConnections
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KeyLifetime = TimeSpan.FromDays(90);

    /// <summary>A session copied from a browser must not become a connection of ninety days, so allowing one takes a sign-in this recent.</summary>
    private static readonly TimeSpan RecentSignIn = TimeSpan.FromMinutes(10);

    /// <summary>Claude's side asks all of them for each answer, so many of them would make every answer slow. The page lets nobody tick more.</summary>
    private const int MostPlaces = 10;

    private readonly AppDbContext _db;
    private readonly IAuthChallenges _codes;
    private readonly ITokenService _tokens;
    private readonly IOrganizationSso _sso;
    private readonly IOrganizationRepository _organizations;
    private readonly IPlatformAdmins _platform;
    private readonly AssistantDoorOptions _door;
    private readonly ILogger<AssistantConnections> _logger;
    private readonly TimeProvider _clock;

    public AssistantConnections(
        AppDbContext db, IAuthChallenges codes, ITokenService tokens, IOrganizationSso sso, IOrganizationRepository organizations,
        IPlatformAdmins platform, IOptions<AssistantDoorOptions> door, ILogger<AssistantConnections> logger, TimeProvider? clock = null)
    {
        _db = db;
        _codes = codes;
        _tokens = tokens;
        _sso = sso;
        _organizations = organizations;
        _platform = platform;
        _door = door.Value;
        _logger = logger;
        _clock = clock ?? TimeProvider.System;
    }

    /// <summary>What the person allowed, kept with the code until Claude's side trades it for a key.</summary>
    private sealed record Allowed(string Challenge, string Access, IReadOnlyList<Guid> OrganizationIds, string SignInMethod, string SecurityStamp, string SecretId);

    private DateTime Now => _clock.GetUtcNow().UtcDateTime;

    public async Task<Result<AssistantStatusDto>> StatusAsync(Guid userId, ClaimsPrincipal session, CancellationToken ct = default)
    {
        if (_door.BackUrl is not { } back) return DomainErrors.AssistantDoor.NotOpen;

        var user = await _db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
        var connections = await Live().Where(c => c.UserId == userId)
            .OrderByDescending(c => c.CreatedAtUtc)
            .Select(c => new AssistantConnectionDto(c.Access, c.Organization.Name, c.CreatedAtUtc, c.LastUsedAtUtc, c.UntilUtc))
            .ToListAsync(ct);
        var places = await _db.OrganizationMembers.Where(m => m.UserId == userId)
            .OrderBy(m => m.Organization.Name)
            .Select(m => new AssistantPlaceDto(m.OrganizationId, m.Organization.Name, m.Organization.ClaudeForTeam, m.Organization.OwnerUser.Email, false))
            .ToListAsync(ct);
        var refusing = await _sso.RefusingAsync([.. places.Where(p => p.Open).Select(p => p.Id)], userId, SignInMethods.Of(session), ct);
        return new AssistantStatusDto(
            Open: true, _door.Changes, back, Account(user), connections,
            [.. places.Select(p => p with { SsoSignInNeeded = refusing.Contains(p.Id) })],
            SignInAgain: !SignedInJustNow(session, user), MayOpen: await _platform.IsPlatformAdminAsync(userId, ct));
    }

    /// <summary>The person pressed "Allow": makes the one-time code and says where to send their browser with it.</summary>
    public async Task<Result<AssistantAllowedDto>> AllowAsync(Guid userId, ClaimsPrincipal session, AllowAssistantRequest request, CancellationToken ct = default)
    {
        if (_door.BackUrl is not { } back) return DomainErrors.AssistantDoor.NotOpen;
        if (!SingleSignOnService.IsS256Challenge(request.Challenge)
            || request.Access is not (AssistantSession.Read or AssistantSession.Change)
            || Ids(request.Places) is not { } organizationIds)
            return DomainErrors.AssistantDoor.Invalid;
        if (request.Access == AssistantSession.Change && !_door.Changes) return DomainErrors.AssistantDoor.ChangesOff;

        // All of what they ticked or nothing: with a part of it, Claude would miss records and nobody would know.
        if (await MembersAsync(userId, organizationIds, ct) is not { } members) return DomainErrors.AssistantDoor.NotOpen;
        var user = members[0].User;
        if (!SignedInJustNow(session, user)) return DomainErrors.AssistantDoor.SignInAgain;
        var signInMethod = SignInMethods.Of(session);
        var refusing = await _sso.RefusingAsync(organizationIds, userId, signInMethod, ct);
        if (members.FirstOrDefault(m => refusing.Contains(m.OrganizationId)) is { } strict) return DomainErrors.AssistantDoor.SsoRequired(strict.Organization.Name);

        var code = AuthChallengeStore.NewSecret();
        await _codes.CreateAsync(
            AuthChallengePurposes.AssistantCode, code, userId,
            JsonSerializer.Serialize(new Allowed(request.Challenge!, request.Access, organizationIds, signInMethod, Stamp(user), _tokens.SecretId)),
            CodeLifetime, ct);
        return new AssistantAllowedDto($"{back}?code={code}");
    }

    /// <summary>Trades the code, and the secret whose hash was in the page's address, for a key for each workspace.</summary>
    public async Task<Result<AssistantKeyDto>> ConnectAsync(ConnectAssistantRequest request, CancellationToken ct = default)
    {
        if (!_door.IsOpen) return DomainErrors.AssistantDoor.NotOpen;

        // Taking the code is the one conditional write that uses it up, so of two requests with the
        // same code one gets keys. A wrong verifier uses it up too: the browser starts again. The
        // connections are saved in that same write: whoever ends everything at this very moment finds
        // the code or the connections, never neither.
        IReadOnlyList<Made> made = [];
        var step = await _codes.TakeAsync(AuthChallengePurposes.AssistantCode, request.Code ?? "", async code =>
        {
            made = await ConnectionsOfAsync(code, request.Verifier, ct);
            return [.. made.Select(m => m.Connection)];
        }, ct);
        if (step == null || made.Count == 0) return DomainErrors.AssistantDoor.Invalid;

        foreach (var (_, connection, _) in made)
            _logger.LogInformation("User {UserId} connected Claude to organization {OrganizationId} ({Access})", connection.UserId, connection.OrganizationId, connection.Access);
        return new AssistantKeyDto(
            made[0].Connection.Access, Account(made[0].Member.User),
            [.. made.Select(m => new AssistantPlaceKeyDto(m.Key, new AssistantKeyPlaceDto(m.Member.OrganizationId, m.Member.Organization.Name)))]);
    }

    private sealed record Made(string Key, AssistantConnection Connection, OrganizationMember Member);

    /// <summary>What an allowed code becomes; nothing when it was not made for this verifier, or when what it stands on is over.</summary>
    private async Task<IReadOnlyList<Made>> ConnectionsOfAsync(AuthChallenge code, string? verifier, CancellationToken ct)
    {
        if (code.UserId is not { } userId || JsonSerializer.Deserialize<Allowed>(code.Payload) is not { } allowed
            || SingleSignOnService.S256(verifier ?? "") != allowed.Challenge)
            return [];

        // Two minutes are enough for a new password or session secret, or for a workspace to change its mind.
        if (await MembersAsync(userId, allowed.OrganizationIds, ct) is not { } members
            || Stamp(members[0].User) != allowed.SecurityStamp || _tokens.SecretId != allowed.SecretId)
            return [];

        var now = Now;
        return [.. members.Select(member =>
        {
            var key = AuthChallengeStore.NewSecret();
            return new Made(key, new AssistantConnection
            {
                Id = Guid.NewGuid(),
                UserId = userId,
                OrganizationId = member.OrganizationId,
                Access = allowed.Access,
                SignInMethod = allowed.SignInMethod,
                SecurityStamp = allowed.SecurityStamp,
                SecretId = allowed.SecretId,
                KeyHash = PasswordResetCrypto.HashRawToken(key),
                CreatedAtUtc = now,
                UntilUtc = now + KeyLifetime,
            }, member);
        })];
    }

    /// <summary>Opens a session with a key, in its one workspace: the CRM's own kind, ten minutes long and marked as Claude's.</summary>
    public async Task<Result<AssistantSessionDto>> OpenSessionAsync(OpenAssistantSessionRequest request, CancellationToken ct = default)
    {
        if (!_door.IsOpen) return DomainErrors.AssistantDoor.NotOpen;
        if (request.Access is not (AssistantSession.Read or AssistantSession.Change)) return DomainErrors.AssistantDoor.Invalid;

        var keyHash = PasswordResetCrypto.HashRawToken(request.Key ?? "");
        var connection = await Live().Include(c => c.User).FirstOrDefaultAsync(c => c.KeyHash == keyHash, ct);
        if (connection == null || !await _sso.AdmitsAsync(connection.OrganizationId, connection.UserId, connection.SignInMethod, ct))
            return DomainErrors.AssistantDoor.ConnectionEnded;
        if (request.Access == AssistantSession.Change && (!_door.Changes || connection.Access != AssistantSession.Change))
            return DomainErrors.AssistantDoor.ChangesOff;

        connection.LastUsedAtUtc = Now;
        await _db.SaveChangesAsync(ct);
        var session = new AssistantSession(connection.Id, connection.OrganizationId, request.Access);
        var expires = Now + SessionLifetime;
        var places = await _db.OrganizationMembers.Where(m => m.UserId == connection.UserId)
            .OrderBy(m => m.Organization.Name)
            .Select(m => new AssistantOwnPlaceDto(m.OrganizationId, m.Organization.Name, m.Organization.ClaudeForTeam))
            .ToListAsync(ct);
        return new AssistantSessionDto(_tokens.GenerateAssistantToken(connection.User, session, connection.SignInMethod, expires), expires, Account(connection.User), places);
    }

    /// <summary>Whether the connection behind a session still stands. AssistantGate asks on every request, so ending one counts at once.</summary>
    public Task<bool> StandsAsync(Guid userId, AssistantSession session, CancellationToken ct = default) =>
        Live().AnyAsync(c => c.Id == session.ConnectionId && c.UserId == userId && c.OrganizationId == session.OrganizationId, ct);

    /// <summary>The person disconnects Claude, everywhere.</summary>
    public async Task<Result> EndAllAsync(Guid userId, CancellationToken ct = default)
    {
        if (!_door.IsOpen) return DomainErrors.AssistantDoor.NotOpen;

        // A code they allowed a moment ago must not become a connection after this. One that becomes
        // one between the look and the save makes the save fail, and the next look finds it.
        for (var attempt = 1; ; attempt++)
        {
            _db.AuthChallenges.RemoveRange(await _db.AuthChallenges
                .Where(c => c.Purpose == AuthChallengePurposes.AssistantCode && c.UserId == userId).ToListAsync(ct));
            await EndAsync(c => c.UserId == userId, ct);
            try
            {
                await _db.SaveChangesAsync(ct);
                break;
            }
            catch (DbUpdateConcurrencyException) when (attempt < 3)
            {
                _db.ChangeTracker.Clear();
            }
        }
        _logger.LogInformation("User {UserId} disconnected Claude", userId);
        return Result.Success();
    }

    /// <summary>Claude's side ends the one connection of a key that it no longer needs, such as when the person disconnected it there. Whether there was one is not said.</summary>
    public async Task<Result> EndByKeyAsync(EndAssistantConnectionRequest? request, CancellationToken ct = default)
    {
        if (!_door.IsOpen) return DomainErrors.AssistantDoor.NotOpen;

        var keyHash = PasswordResetCrypto.HashRawToken(request?.Key ?? "");
        var ended = await EndAsync(c => c.KeyHash == keyHash, ct);
        await _db.SaveChangesAsync(ct);
        foreach (var connection in ended)
            _logger.LogInformation("Claude's side disconnected user {UserId} from organization {OrganizationId}", connection.UserId, connection.OrganizationId);
        return Result.Success();
    }

    /// <summary>Turns "Claude for the team" on or off for a workspace. Off ends its connections at once.</summary>
    /// <remarks>
    /// Anybody can register and manage a workspace of their own, but Claude's side belongs to the
    /// people who run the platform. So opening one takes them; closing it, whoever manages it.
    /// </remarks>
    public async Task<Result> SetForTeamAsync(Guid organizationId, Guid userId, bool on, CancellationToken ct = default)
    {
        if (!_door.IsOpen) return DomainErrors.AssistantDoor.NotOpen;
        var permissions = await _organizations.PermissionsAsync(userId, organizationId, ct);
        if (permissions == null) return DomainErrors.Organization.NotMember;
        if (!permissions.Contains(MemberPermissions.ManageSettings))
            return DomainErrors.Permission.Missing(MemberPermissions.ManageSettings, "turn Claude on or off for the team");
        if (on && !await _platform.IsPlatformAdminAsync(userId, ct)) return DomainErrors.AssistantDoor.PlatformAdminsOnly;

        var organization = await _db.Organizations.FirstAsync(o => o.Id == organizationId, ct);
        // Opening ends them as well: one that was being made while the workspace closed is not to come alive again.
        if (organization.ClaudeForTeam != on) await EndAsync(c => c.OrganizationId == organizationId, ct);
        organization.ClaudeForTeam = on;
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Claude for the team turned {State} in organization {OrganizationId} by {UserId}", on ? "on" : "off", organizationId, userId);
        return Result.Success();
    }

    /// <summary>
    /// The connections that still work: not ended, not too old, with the password and the session
    /// secret of the time, and in a workspace that lets Claude in and that the person has belonged to
    /// ever since. Somebody who left and is added again allows it again.
    /// </summary>
    private IQueryable<AssistantConnection> Live()
    {
        var now = Now;
        var secretId = _tokens.SecretId;
        return _db.AssistantConnections.IgnoreQueryFilters().Where(c =>
            c.EndedAtUtc == null
            && c.UntilUtc > now
            && c.SecurityStamp == (c.User.SecurityStamp ?? "")
            && c.SecretId == secretId
            && c.Organization.ClaudeForTeam
            && c.Organization.Members.Any(m => m.UserId == c.UserId && m.JoinedAtUtc <= c.CreatedAtUtc));
    }

    /// <summary>Ends those that have not ended yet, and gives them back; the caller saves.</summary>
    private async Task<IReadOnlyList<AssistantConnection>> EndAsync(Expression<Func<AssistantConnection, bool>> which, CancellationToken ct)
    {
        var now = Now;
        var standing = await _db.AssistantConnections.IgnoreQueryFilters().Where(c => c.EndedAtUtc == null).Where(which).ToListAsync(ct);
        foreach (var connection in standing) connection.EndedAtUtc = now;
        return standing;
    }

    /// <summary>The person in each of these workspaces, by name; null when one of them does not let Claude in, or they do not belong to it.</summary>
    private async Task<IReadOnlyList<OrganizationMember>?> MembersAsync(Guid userId, IReadOnlyList<Guid> organizationIds, CancellationToken ct)
    {
        var members = await _db.OrganizationMembers.AsNoTracking().Include(m => m.User).Include(m => m.Organization)
            .Where(m => m.UserId == userId && organizationIds.Contains(m.OrganizationId) && m.Organization.ClaudeForTeam)
            .OrderBy(m => m.Organization.Name).ThenBy(m => m.OrganizationId)
            .ToListAsync(ct);
        return members.Count > 0 && members.Count == organizationIds.Count ? members : null;
    }

    /// <summary>The workspaces that were ticked, each once; null when there is none, or something that is no id.</summary>
    private static IReadOnlyList<Guid>? Ids(IReadOnlyList<string>? places) =>
        places is { Count: > 0 and <= MostPlaces } && places.All(place => Guid.TryParse(place, out _)) ? [.. places.Select(Guid.Parse).Distinct()] : null;

    /// <summary>Whether the session began in the last minutes and, unlike the check every request passes, with the stamp of this very moment.</summary>
    private bool SignedInJustNow(ClaimsPrincipal session, User user) =>
        long.TryParse(session.FindFirst(JwtRegisteredClaimNames.Iat)?.Value, out var seconds)
        && DateTimeOffset.FromUnixTimeSeconds(seconds) > _clock.GetUtcNow() - RecentSignIn
        && session.FindFirst(JwtTokenService.SecurityStampClaim)?.Value == Stamp(user);

    private static string Stamp(User user) => user.SecurityStamp ?? "";

    private static AssistantAccountDto Account(User user) => new(user.Id, user.Email, user.Name);
}
