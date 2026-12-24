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
/// themselves and one workspace. Claude's side gets a one-time code through their browser,
/// trades it for a key, and opens sessions of ten minutes with the key.
/// </summary>
/// <remarks>
/// A person has connections in several workspaces and Claude's side names none, so every read
/// here ignores the workspace filter and says whose connection it wants instead.
/// </remarks>
public sealed class AssistantConnections
{
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan KeyLifetime = TimeSpan.FromDays(90);

    /// <summary>A session copied from a browser must not become a connection of ninety days, so allowing one takes a sign-in this recent.</summary>
    private static readonly TimeSpan RecentSignIn = TimeSpan.FromMinutes(10);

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
    private sealed record Allowed(string Challenge, string Access, Guid OrganizationId, string SignInMethod, string SecurityStamp, string SecretId);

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
            .Select(m => new AssistantPlaceDto(m.OrganizationId, m.Organization.Name, m.Organization.ClaudeForTeam, m.Organization.OwnerUser.Email))
            .ToListAsync(ct);
        return new AssistantStatusDto(
            Open: true, _door.Changes, back, Account(user), connections, places,
            SignInAgain: !SignedInJustNow(session, user), MayOpen: await _platform.IsPlatformAdminAsync(userId, ct));
    }

    /// <summary>The person pressed "Allow": makes the one-time code and says where to send their browser with it.</summary>
    public async Task<Result<AssistantAllowedDto>> AllowAsync(Guid userId, ClaimsPrincipal session, AllowAssistantRequest request, CancellationToken ct = default)
    {
        if (_door.BackUrl is not { } back) return DomainErrors.AssistantDoor.NotOpen;
        if (!SingleSignOnService.IsS256Challenge(request.Challenge)
            || request.Access is not (AssistantSession.Read or AssistantSession.Change)
            || !Guid.TryParse(request.Place, out var organizationId))
            return DomainErrors.AssistantDoor.Invalid;
        if (request.Access == AssistantSession.Change && !_door.Changes) return DomainErrors.AssistantDoor.ChangesOff;

        if (await MemberAsync(userId, organizationId, ct) is not { } member) return DomainErrors.AssistantDoor.NotOpen;
        if (!SignedInJustNow(session, member.User)) return DomainErrors.AssistantDoor.SignInAgain;
        var signInMethod = SignInMethods.Of(session);
        if (!await _sso.AdmitsAsync(organizationId, userId, signInMethod, ct)) return DomainErrors.AssistantDoor.SsoRequired(member.Organization.Name);

        var code = AuthChallengeStore.NewSecret();
        await _codes.CreateAsync(
            AuthChallengePurposes.AssistantCode, code, userId,
            JsonSerializer.Serialize(new Allowed(request.Challenge!, request.Access, organizationId, signInMethod, Stamp(member.User), _tokens.SecretId)),
            CodeLifetime, ct);
        return new AssistantAllowedDto($"{back}?code={code}");
    }

    /// <summary>Trades the code, and the secret whose hash was in the page's address, for a key.</summary>
    public async Task<Result<AssistantKeyDto>> ConnectAsync(ConnectAssistantRequest request, CancellationToken ct = default)
    {
        if (!_door.IsOpen) return DomainErrors.AssistantDoor.NotOpen;

        // Taking the code is the one conditional write that uses it up, so of two requests with the
        // same code one gets a key. A wrong verifier uses it up too: the browser starts again. The
        // connection is saved in that same write: whoever ends everything at this very moment finds
        // the code or the connection, never neither.
        var key = AuthChallengeStore.NewSecret();
        (AssistantConnection Connection, OrganizationMember Member)? made = null;
        var step = await _codes.TakeAsync(AuthChallengePurposes.AssistantCode, request.Code ?? "", async code =>
        {
            made = await ConnectionOfAsync(code, request.Verifier, key, ct);
            return made?.Connection;
        }, ct);
        if (step == null || made is not var (connection, member)) return DomainErrors.AssistantDoor.Invalid;

        _logger.LogInformation("User {UserId} connected Claude to organization {OrganizationId} ({Access})", connection.UserId, connection.OrganizationId, connection.Access);
        return new AssistantKeyDto(key, connection.Access, Account(member.User), member.Organization.Name);
    }

    /// <summary>What an allowed code becomes; null when it was not made for this verifier, or when what it stands on is over.</summary>
    private async Task<(AssistantConnection, OrganizationMember)?> ConnectionOfAsync(AuthChallenge code, string? verifier, string key, CancellationToken ct)
    {
        if (code.UserId is not { } userId || JsonSerializer.Deserialize<Allowed>(code.Payload) is not { } allowed
            || SingleSignOnService.S256(verifier ?? "") != allowed.Challenge)
            return null;

        // Two minutes are enough for a new password or session secret, or for the workspace to change its mind.
        if (await MemberAsync(userId, allowed.OrganizationId, ct) is not { } member
            || Stamp(member.User) != allowed.SecurityStamp || _tokens.SecretId != allowed.SecretId)
            return null;

        var now = Now;
        return (new AssistantConnection
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            OrganizationId = allowed.OrganizationId,
            Access = allowed.Access,
            SignInMethod = allowed.SignInMethod,
            SecurityStamp = allowed.SecurityStamp,
            SecretId = allowed.SecretId,
            KeyHash = PasswordResetCrypto.HashRawToken(key),
            CreatedAtUtc = now,
            UntilUtc = now + KeyLifetime,
        }, member);
    }

    /// <summary>Opens a session with the key: the CRM's own kind, ten minutes long and marked as Claude's.</summary>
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
        return new AssistantSessionDto(_tokens.GenerateAssistantToken(connection.User, session, connection.SignInMethod, expires), expires);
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

    /// <summary>Ends those that have not ended yet; the caller saves.</summary>
    private async Task EndAsync(Expression<Func<AssistantConnection, bool>> which, CancellationToken ct)
    {
        var now = Now;
        foreach (var connection in await _db.AssistantConnections.IgnoreQueryFilters().Where(c => c.EndedAtUtc == null).Where(which).ToListAsync(ct))
            connection.EndedAtUtc = now;
    }

    /// <summary>The person in a workspace that lets Claude in; null when it does not, or they do not belong to it.</summary>
    private Task<OrganizationMember?> MemberAsync(Guid userId, Guid organizationId, CancellationToken ct) =>
        _db.OrganizationMembers.AsNoTracking().Include(m => m.User).Include(m => m.Organization)
            .FirstOrDefaultAsync(m => m.UserId == userId && m.OrganizationId == organizationId && m.Organization.ClaudeForTeam, ct);

    /// <summary>Whether the session began in the last minutes and, unlike the check every request passes, with the stamp of this very moment.</summary>
    private bool SignedInJustNow(ClaimsPrincipal session, User user) =>
        long.TryParse(session.FindFirst(JwtRegisteredClaimNames.Iat)?.Value, out var seconds)
        && DateTimeOffset.FromUnixTimeSeconds(seconds) > _clock.GetUtcNow() - RecentSignIn
        && session.FindFirst(JwtTokenService.SecurityStampClaim)?.Value == Stamp(user);

    private static string Stamp(User user) => user.SecurityStamp ?? "";

    private static AssistantAccountDto Account(User user) => new(user.Id, user.Email, user.Name);
}
