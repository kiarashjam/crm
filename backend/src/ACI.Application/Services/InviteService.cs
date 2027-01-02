using ACI.Application.Common;
using ACI.Application.Configuration;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ACI.Application.Services;

public sealed class InviteService : IInviteService
{
    private readonly IInviteRepository _inviteRepository;
    private readonly IOrganizationRepository _organizationRepository;
    private readonly IUserRepository _userRepository;
    private readonly IEmailSender _emailSender;
    private readonly EmailSettings _emailSettings;
    private readonly ILogger<InviteService> _logger;

    public InviteService(
        IInviteRepository inviteRepository,
        IOrganizationRepository organizationRepository,
        IUserRepository userRepository,
        IEmailSender emailSender,
        IOptions<EmailSettings> emailSettings,
        ILogger<InviteService> logger)
    {
        _inviteRepository = inviteRepository;
        _organizationRepository = organizationRepository;
        _userRepository = userRepository;
        _emailSender = emailSender;
        _emailSettings = emailSettings.Value;
        _logger = logger;
    }

    public async Task<Result<InviteDto>> CreateInviteAsync(Guid organizationId, Guid userId, CreateInviteRequest request, CancellationToken ct = default)
    {
        _logger.LogInformation("Creating invite for organization {OrganizationId} by user {UserId}", organizationId, userId);

        var org = await _organizationRepository.GetByIdAsync(organizationId, ct);
        if (org == null)
        {
            _logger.LogWarning("Organization {OrganizationId} not found when creating invite", organizationId);
            return Result.Failure<InviteDto>(DomainErrors.Organization.NotFound);
        }

        if (!await _organizationRepository.HasPermissionAsync(userId, organizationId, MemberPermissions.ManageMembers, ct))
        {
            _logger.LogWarning("User {UserId} may not manage the members of organization {OrganizationId}", userId, organizationId);
            return Result.Failure<InviteDto>(DomainErrors.Permission.Missing(MemberPermissions.ManageMembers));
        }
        // Accepting gives them the preset chosen, else what Members could always do; nobody
        // invites someone to more than they can do themselves.
        PermissionPreset? preset = null;
        if (!string.IsNullOrWhiteSpace(request.Preset))
        {
            preset = MemberPermissions.FindPreset(request.Preset);
            if (preset == null || preset == MemberPermissions.Owner) return Result.Failure<InviteDto>(UnknownPreset);
        }
        if (!await _organizationRepository.HoldsAllAsync(userId, organizationId, preset?.Permissions ?? MemberPermissions.LegacyMember, ct))
            return Result.Failure<InviteDto>(DomainErrors.Permission.MoreThanYourOwn);

        var email = (request.Email ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(email))
        {
            _logger.LogWarning("Empty email provided for invite");
            return Result.Failure<InviteDto>(DomainErrors.Contact.EmailRequired);
        }

        var existingUser = await _userRepository.GetByEmailAsync(email, ct);
        if (existingUser != null && await _organizationRepository.IsMemberAsync(existingUser.Id, organizationId, ct))
        {
            _logger.LogWarning("User with email {Email} is already a member of organization {OrganizationId}", email, organizationId);
            return Result.Failure<InviteDto>(DomainErrors.Organization.AlreadyMember);
        }

        // The link in the email is what proves the person accepting reads this inbox,
        // so only its hash is kept: a copy of the table cannot accept anything.
        var rawToken = PasswordResetCrypto.CreateRawToken();
        var invite = new Invite
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Email = email,
            TokenHash = PasswordResetCrypto.HashRawToken(rawToken),
            ExpiresAtUtc = DateTime.UtcNow.Add(AccountEmailContent.InvitationLifetime),
            CreatedAtUtc = DateTime.UtcNow,
            PermissionPreset = preset?.Key,
        };

        // Mailed first, kept only once it is sent. The emailed link is the only way to
        // accept, so an invitation whose email did not go out could never be used, yet
        // it would be listed as pending and reported as sent.
        var inviter = await _userRepository.GetByIdAsync(userId, ct);
        var acceptUrl = BuildAcceptUrl(rawToken);
        var sent = await _emailSender.SendOrganizationInviteEmailAsync(
            email, org.Name, inviter?.Name ?? string.Empty, acceptUrl, invite.PermissionPreset, ct);
        if (!sent)
        {
            _logger.LogError("Invite not created: could not send the invitation email to {Email}", email);
            return Result.Failure<InviteDto>(EmailNotSent);
        }

        await _inviteRepository.AddAsync(invite, ct);

        _logger.LogInformation("Invite {InviteId} created for email {Email} to organization {OrganizationId}", invite.Id, email, organizationId);
        return Result.Success(new InviteDto(invite.Id, org.Id, org.Name, invite.Email, invite.ExpiresAtUtc, invite.CreatedAtUtc, invite.PermissionPreset));
    }

    private static readonly Error UnknownPreset = new(
        "Invite.UnknownPreset", "That is not one of the presets. Pick Manager, Sales rep, Membership director, Finance, Front desk, Read-only accountant or Read-only.");

    public async Task<Result<InviteDto>> ResendInviteAsync(Guid inviteId, Guid userId, CancellationToken ct = default)
    {
        _logger.LogInformation("User {UserId} resending invite {InviteId}", userId, inviteId);

        var invite = await _inviteRepository.GetByIdAsync(inviteId, ct);
        if (invite == null)
        {
            _logger.LogWarning("Resend failed: invite {InviteId} not found", inviteId);
            return Result.Failure<InviteDto>(DomainErrors.Invite.NotFound);
        }

        if (invite.AcceptedByUserId != null)
        {
            _logger.LogWarning("Resend failed: invite {InviteId} has already been accepted", inviteId);
            return Result.Failure<InviteDto>(DomainErrors.Invite.AlreadyAccepted);
        }

        var org = await _organizationRepository.GetByIdAsync(invite.OrganizationId, ct);
        if (org == null)
        {
            _logger.LogWarning("Resend failed: organization {OrganizationId} not found", invite.OrganizationId);
            return Result.Failure<InviteDto>(DomainErrors.Organization.NotFound);
        }

        if (!await _organizationRepository.HasPermissionAsync(userId, invite.OrganizationId, MemberPermissions.ManageMembers, ct))
        {
            _logger.LogWarning("User {UserId} may not manage the members of organization {OrganizationId}", userId, invite.OrganizationId);
            return Result.Failure<InviteDto>(DomainErrors.Permission.Missing(MemberPermissions.ManageMembers));
        }

        // Only the hash of the first link was kept, so this email carries a new one.
        var rawToken = PasswordResetCrypto.CreateRawToken();
        var inviter = await _userRepository.GetByIdAsync(userId, ct);
        var sent = await _emailSender.SendOrganizationInviteEmailAsync(
            invite.Email, org.Name, inviter?.Name ?? string.Empty, BuildAcceptUrl(rawToken), invite.PermissionPreset, ct);

        if (!sent)
        {
            // Surfaced to the caller on purpose: "resend" that silently does nothing is
            // indistinguishable from a mail server that is not configured at all. The
            // link sent before keeps working: nothing replaced it.
            _logger.LogError("Resend failed: could not send invitation email to {Email}", invite.Email);
            return Result.Failure<InviteDto>(EmailNotSent);
        }

        // The new link replaces the old one, which stops working. Give the recipient a
        // full window again — an invitation worth re-sending is usually one that sat
        // unseen, and an already-expired link would be useless.
        invite.TokenHash = PasswordResetCrypto.HashRawToken(rawToken);
        invite.ExpiresAtUtc = DateTime.UtcNow.Add(AccountEmailContent.InvitationLifetime);
        await _inviteRepository.UpdateAsync(invite, ct);

        _logger.LogInformation("Invite {InviteId} re-sent to {Email}", inviteId, invite.Email);
        return Result.Success(new InviteDto(invite.Id, org.Id, org.Name, invite.Email, invite.ExpiresAtUtc, invite.CreatedAtUtc, invite.PermissionPreset));
    }

    public async Task<Result> WithdrawInviteAsync(Guid inviteId, Guid userId, CancellationToken ct = default)
    {
        _logger.LogInformation("User {UserId} withdrawing invite {InviteId}", userId, inviteId);

        // Asked for by id: one of a workspace they are not in is answered as one that does not exist.
        var invite = await _inviteRepository.GetByIdAsync(inviteId, ct);
        if (invite == null || !await _organizationRepository.IsMemberAsync(userId, invite.OrganizationId, ct))
        {
            _logger.LogWarning("Withdrawal failed: invite {InviteId} not found for user {UserId}", inviteId, userId);
            return Result.Failure(DomainErrors.Invite.NotFound);
        }

        if (!await _organizationRepository.HasPermissionAsync(userId, invite.OrganizationId, MemberPermissions.ManageMembers, ct))
        {
            _logger.LogWarning("User {UserId} may not manage the members of organization {OrganizationId}", userId, invite.OrganizationId);
            return Result.Failure(DomainErrors.Permission.Missing(MemberPermissions.ManageMembers));
        }

        if (invite.AcceptedByUserId != null)
        {
            _logger.LogWarning("Withdrawal failed: invite {InviteId} has already been accepted", inviteId);
            return Result.Failure(DomainErrors.Invite.AlreadyAccepted);
        }

        await _inviteRepository.EndAsync(invite.OrganizationId, invite.Email, ct);

        _logger.LogInformation("Invite {InviteId} withdrawn by user {UserId}", inviteId, userId);
        return Result.Success();
    }

    private static readonly Error EmailNotSent = new(
        "Invite.EmailNotSent",
        "The invitation could not be emailed. Check the server's email settings (SendGrid API key and a verified sender address).");

    public async Task<Result<IReadOnlyList<InviteDto>>> ListPendingInvitesAsync(Guid organizationId, Guid userId, CancellationToken ct = default)
    {
        _logger.LogInformation("Listing pending invites for organization {OrganizationId} by user {UserId}", organizationId, userId);

        var org = await _organizationRepository.GetByIdAsync(organizationId, ct);
        if (org == null)
        {
            _logger.LogWarning("Organization {OrganizationId} not found", organizationId);
            return Result.Failure<IReadOnlyList<InviteDto>>(DomainErrors.Organization.NotFound);
        }

        if (!await _organizationRepository.HasPermissionAsync(userId, organizationId, MemberPermissions.ManageMembers, ct))
        {
            _logger.LogWarning("User {UserId} may not manage the members of organization {OrganizationId}", userId, organizationId);
            return Result.Failure<IReadOnlyList<InviteDto>>(DomainErrors.Permission.Missing(MemberPermissions.ManageMembers));
        }

        var list = await _inviteRepository.ListPendingByOrganizationIdAsync(organizationId, ct);
        var dtos = list.Select(i => new InviteDto(i.Id, i.OrganizationId, org.Name, i.Email, i.ExpiresAtUtc, i.CreatedAtUtc, i.PermissionPreset)).ToList();

        _logger.LogInformation("Found {Count} pending invites for organization {OrganizationId}", dtos.Count, organizationId);
        return Result.Success<IReadOnlyList<InviteDto>>(dtos);
    }

    public async Task<Result<InviteDto>> AcceptInviteAsync(string token, Guid userId, CancellationToken ct = default)
    {
        _logger.LogInformation("User {UserId} attempting to accept invite with token", userId);

        if (string.IsNullOrWhiteSpace(token))
        {
            _logger.LogWarning("Empty invite token provided");
            return Result.Failure<InviteDto>(DomainErrors.Invite.InvalidToken);
        }

        var invite = await _inviteRepository.GetByTokenHashAsync(PasswordResetCrypto.HashRawToken(token.Trim()), ct);
        if (invite == null)
        {
            _logger.LogWarning("Invite with provided token not found");
            return Result.Failure<InviteDto>(DomainErrors.Invite.NotFound);
        }

        if (invite.AcceptedByUserId != null)
        {
            _logger.LogWarning("Invite {InviteId} has already been accepted", invite.Id);
            return Result.Failure<InviteDto>(DomainErrors.Invite.AlreadyAccepted);
        }

        if (invite.ExpiresAtUtc < DateTime.UtcNow)
        {
            _logger.LogWarning("Invite {InviteId} has expired", invite.Id);
            return Result.Failure<InviteDto>(DomainErrors.Invite.Expired);
        }

        var user = await _userRepository.GetByIdAsync(userId, ct);
        if (user == null || !string.Equals(user.Email.Trim(), invite.Email.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning("User {UserId} email does not match invite email", userId);
            return Result.Failure<InviteDto>(DomainErrors.Invite.EmailMismatch);
        }

        // Anyone can register an address before its owner does. Joining a workspace
        // needs an account that has confirmed it, as well as the link from the email.
        if (user.EmailVerifiedAtUtc == null)
        {
            _logger.LogWarning("User {UserId} tried to accept invite {InviteId} before confirming their email", userId, invite.Id);
            return Result.Failure<InviteDto>(DomainErrors.Auth.EmailNotVerified);
        }

        if (await _organizationRepository.IsMemberAsync(userId, invite.OrganizationId, ct))
        {
            _logger.LogWarning("User {UserId} is already a member of organization {OrganizationId}", userId, invite.OrganizationId);
            return Result.Failure<InviteDto>(DomainErrors.Organization.AlreadyMember);
        }

        // Atomically claim the invite so two concurrent accepts don't both add the member.
        var claimed = await _inviteRepository.TryClaimAsync(invite.Id, userId, ct);
        if (!claimed)
        {
            // Loser of a race, OR this user already claimed it but a previous AddMemberAsync failed
            // (leaving claimed-but-not-a-member). Recover the latter case so the user isn't stuck.
            var current = await _inviteRepository.GetByIdAsync(invite.Id, ct);
            if (current?.AcceptedByUserId != userId)
            {
                _logger.LogWarning("Invite {InviteId} was claimed by another concurrent request", invite.Id);
                return Result.Failure<InviteDto>(DomainErrors.Invite.AlreadyAccepted);
            }
            _logger.LogInformation("Invite {InviteId} already claimed by user {UserId}; completing add-member step", invite.Id, userId);
        }

        // With the preset they were invited with (its role with it), else as a Member, as before presets.
        if (MemberPermissions.FindPreset(invite.PermissionPreset) is { } joinsAs && joinsAs != MemberPermissions.Owner)
            await _organizationRepository.AddMemberAsync(invite.OrganizationId, userId,
                MemberPermissions.RoleFor(joinsAs, joinsAs.Permissions.ToHashSet(StringComparer.Ordinal)), joinsAs.Key, ct);
        else
            await _organizationRepository.AddMemberAsync(invite.OrganizationId, userId, OrgMemberRole.Member, ct);
        // They have joined: another invitation still open to them is not needed any more.
        await _inviteRepository.EndAsync(invite.OrganizationId, invite.Email, ct);

        _logger.LogInformation("User {UserId} accepted invite {InviteId} to organization {OrganizationId}", userId, invite.Id, invite.OrganizationId);
        return Result.Success(new InviteDto(invite.Id, invite.OrganizationId, invite.Organization.Name, invite.Email, invite.ExpiresAtUtc, invite.CreatedAtUtc, invite.PermissionPreset));
    }

    public async Task<Result<IReadOnlyList<InviteDto>>> ListMyPendingInvitesAsync(Guid userId, CancellationToken ct = default)
    {
        _logger.LogInformation("Listing pending invites for user {UserId}", userId);

        var user = await _userRepository.GetByIdAsync(userId, ct);
        if (user == null)
        {
            _logger.LogWarning("User {UserId} not found", userId);
            return Result.Failure<IReadOnlyList<InviteDto>>(DomainErrors.Auth.EmailNotFound);
        }

        // An unconfirmed account may not own the address, so it is not told who invited it.
        var email = user.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        if (string.IsNullOrEmpty(email) || user.EmailVerifiedAtUtc == null)
        {
            return Result.Success<IReadOnlyList<InviteDto>>(Array.Empty<InviteDto>());
        }

        var list = await _inviteRepository.ListPendingByEmailAsync(email, ct);
        var dtos = list.Select(i => new InviteDto(i.Id, i.OrganizationId, i.Organization.Name, i.Email, i.ExpiresAtUtc, i.CreatedAtUtc, i.PermissionPreset)).ToList();

        _logger.LogInformation("Found {Count} pending invites for user {UserId}", dtos.Count, userId);
        return Result.Success<IReadOnlyList<InviteDto>>(dtos);
    }

    /// <summary>
    /// The accept page, carrying the invitation's one-time token. Accepting needs this
    /// token: it is the only proof that the person accepting received the email.
    /// </summary>
    private string BuildAcceptUrl(string rawToken)
    {
        var baseUrl = (_emailSettings.FrontendBaseUrl ?? string.Empty).Trim().TrimEnd('/');
        return $"{baseUrl}/invites/accept?token={Uri.EscapeDataString(rawToken)}";
    }
}
