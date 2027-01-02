using ACI.Application.Common;
using ACI.Application.Configuration;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.Infrastructure.Persistence;
using ACI.Infrastructure.Repositories;
using ACI.WebApi.Tests.Helpers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ACI.WebApi.Tests;

/// <summary>
/// Accepting an invitation: the emailed token, an account on the invited address, and
/// a confirmed address. All three, or nobody joins.
/// </summary>
/// <remarks>
/// The accept claims the invite with ExecuteUpdateAsync, which the in-memory provider
/// the HTTP tests use cannot run, so these run the real service and repositories on
/// SQLite. The HTTP side (no accept-by-id, 403 for an unconfirmed account) is in
/// <see cref="EmailVerificationTests"/>.
/// </remarks>
public class InviteAcceptanceTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly AppDbContext _db;
    private readonly InviteService _invites;
    private readonly List<string> _acceptUrls = new();
    /// <summary>The preset each invitation email was told the invitee joins with.</summary>
    private readonly List<string?> _emailedPresets = new();
    /// <summary>False: the mail server refuses, and the invitee receives nothing.</summary>
    private bool _mailGoesOut = true;
    private readonly Guid _ownerId = Guid.NewGuid();
    private readonly Guid _orgId = Guid.NewGuid();

    public InviteAcceptanceTests()
    {
        _db = SqliteDb.Open(_connection);
        var sender = new Mock<IEmailSender>();
        sender.Setup(s => s.SendOrganizationInviteEmailAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((string _, string _, string _, string url, string? preset, CancellationToken _) =>
            {
                if (!_mailGoesOut) return;
                _acceptUrls.Add(url);
                _emailedPresets.Add(preset);
            })
            .ReturnsAsync(() => _mailGoesOut);
        _invites = new InviteService(
            new InviteRepository(_db),
            new OrganizationRepository(_db),
            new UserRepository(_db),
            sender.Object,
            Options.Create(new EmailSettings { FrontendBaseUrl = "https://crm.example.ch" }),
            NullLogger<InviteService>.Instance);

        _db.Users.Add(new User { Id = _ownerId, Name = "Manager", Email = "manager@club.ch", CreatedAtUtc = DateTime.UtcNow, EmailVerifiedAtUtc = DateTime.UtcNow });
        _db.Organizations.Add(new Organization { Id = _orgId, Name = "Pavillon 46", OwnerUserId = _ownerId, CreatedAtUtc = DateTime.UtcNow });
        _db.OrganizationMembers.Add(new OrganizationMember { OrganizationId = _orgId, UserId = _ownerId, Role = OrgMemberRole.Owner, JoinedAtUtc = DateTime.UtcNow });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private Guid Account(string email, bool confirmed)
    {
        var id = Guid.NewGuid();
        _db.Users.Add(new User
        {
            Id = id, Name = email, Email = email, CreatedAtUtc = DateTime.UtcNow,
            EmailVerifiedAtUtc = confirmed ? DateTime.UtcNow : null,
        });
        _db.SaveChanges();
        return id;
    }

    private async Task<string> InviteAsync(string email, string? preset = null)
    {
        var created = await _invites.CreateInviteAsync(_orgId, _ownerId, new CreateInviteRequest { Email = email, Preset = preset });
        created.IsSuccess.Should().BeTrue(created.IsFailure ? created.Error.Description : "");
        var url = _acceptUrls.Last();
        url.Should().StartWith("https://crm.example.ch/invites/accept?token=");
        return Uri.UnescapeDataString(url[(url.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..]);
    }

    /// <summary>An invitation that is open beside whatever else is, as a row from before a newer one ended the older.</summary>
    private string OpenBeside(string email, string? preset = null, Guid? organizationId = null)
    {
        var token = PasswordResetCrypto.CreateRawToken();
        _db.Invites.Add(new Invite
        {
            Id = Guid.NewGuid(), OrganizationId = organizationId ?? _orgId, Email = email, TokenHash = PasswordResetCrypto.HashRawToken(token),
            CreatedAtUtc = DateTime.UtcNow.AddDays(-2), ExpiresAtUtc = DateTime.UtcNow.AddDays(5), PermissionPreset = preset,
        });
        _db.SaveChanges();
        return token;
    }

    private Guid InviteOf(string token) => _db.Invites.AsNoTracking().Single(i => i.TokenHash == PasswordResetCrypto.HashRawToken(token)).Id;

    private async Task<IEnumerable<string?>> OpenPresetsAsync() => (await _invites.ListPendingInvitesAsync(_orgId, _ownerId)).Value.Select(i => i.Preset);

    private string? PresetOf(Guid userId) => _db.OrganizationMembers.AsNoTracking().Single(m => m.OrganizationId == _orgId && m.UserId == userId).PermissionPreset;

    private bool IsMember(Guid userId) => _db.OrganizationMembers.Any(m => m.OrganizationId == _orgId && m.UserId == userId);

    [Fact]
    public async Task TheInviteeJoinsWithTheEmailedLink()
    {
        var token = await InviteAsync("newhire@club.ch");
        var newHire = Account("newhire@club.ch", confirmed: true);

        var accepted = await _invites.AcceptInviteAsync(token, newHire);

        accepted.IsSuccess.Should().BeTrue(accepted.IsFailure ? accepted.Error.Description : "");
        IsMember(newHire).Should().BeTrue();
    }

    [Fact]
    public async Task AnUnconfirmedAccountOnTheInvitedAddressDoesNotJoin()
    {
        var token = await InviteAsync("newhire@club.ch");
        var squatter = Account("newhire@club.ch", confirmed: false);

        var accepted = await _invites.AcceptInviteAsync(token, squatter);

        accepted.Error.Code.Should().Be("Auth.EmailNotVerified");
        IsMember(squatter).Should().BeFalse();
        (await _invites.ListMyPendingInvitesAsync(squatter)).Value.Should().BeEmpty();
    }

    [Fact]
    public async Task AnyOtherTokenDoesNotJoin_IncludingTheStoredHash()
    {
        await InviteAsync("newhire@club.ch");
        var newHire = Account("newhire@club.ch", confirmed: true);
        var storedHash = _db.Invites.Single().TokenHash;

        (await _invites.AcceptInviteAsync(storedHash, newHire)).IsFailure.Should().BeTrue("a copy of the table accepts nothing");
        (await _invites.AcceptInviteAsync("not-the-token", newHire)).IsFailure.Should().BeTrue();
        IsMember(newHire).Should().BeFalse();
    }

    [Fact]
    public async Task AnInvitationWhoseEmailDidNotGoOutIsNotCreated()
    {
        // Only the emailed link accepts. An invitation saved without its email reaching
        // anyone could never be used, yet was listed as pending and reported as sent.
        _mailGoesOut = false;

        var created = await _invites.CreateInviteAsync(_orgId, _ownerId, new CreateInviteRequest { Email = "newhire@club.ch" });

        created.IsFailure.Should().BeTrue();
        created.Error.Code.Should().Be("Invite.EmailNotSent");
        _db.Invites.Should().BeEmpty();
    }

    [Fact]
    public async Task AResendThatCannotBeEmailedKeepsTheLinkAlreadySent()
    {
        var first = await InviteAsync("newhire@club.ch");
        var newHire = Account("newhire@club.ch", confirmed: true);
        _mailGoesOut = false;

        (await _invites.ResendInviteAsync(_db.Invites.Single().Id, _ownerId)).IsFailure.Should().BeTrue();

        (await _invites.AcceptInviteAsync(first, newHire)).IsSuccess.Should().BeTrue("nothing replaced the link the invitee has");
    }

    [Fact]
    public async Task ResendingReplacesTheLink()
    {
        var first = await InviteAsync("newhire@club.ch");
        var resent = await _invites.ResendInviteAsync(_db.Invites.Single().Id, _ownerId);
        resent.IsSuccess.Should().BeTrue();
        var url = _acceptUrls.Last();
        var second = Uri.UnescapeDataString(url[(url.IndexOf("token=", StringComparison.Ordinal) + "token=".Length)..]);
        var newHire = Account("newhire@club.ch", confirmed: true);

        (await _invites.AcceptInviteAsync(first, newHire)).IsFailure.Should().BeTrue("the first link was replaced");
        (await _invites.AcceptInviteAsync(second, newHire)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task AnInviteeInvitedAsReadOnly_JoinsReadOnly_NotAsAMember()
    {
        var token = await InviteAsync("founder@club.ch", "read_only");
        _db.Invites.Single().PermissionPreset.Should().Be("read_only");
        var founder = Account("founder@club.ch", confirmed: true);

        var accepted = await _invites.AcceptInviteAsync(token, founder);

        accepted.IsSuccess.Should().BeTrue(accepted.IsFailure ? accepted.Error.Description : "");
        accepted.Value.Preset.Should().Be("read_only");
        var joined = _db.OrganizationMembers.AsNoTracking().Single(m => m.OrganizationId == _orgId && m.UserId == founder);
        (joined.Role, joined.PermissionPreset).Should().Be((OrgMemberRole.Viewer, "read_only"),
            "they join with the preset they were invited with, never first as a Member who can edit, delete and export");
    }

    [Fact]
    public async Task TheInvitationEmailIsToldThePresetTheyJoinWith_AndSoIsItsResend()
    {
        // So the email can say what they will be able to do: "You'll join as Read-only".
        await InviteAsync("founder@club.ch", "read_only");
        (await _invites.ResendInviteAsync(_db.Invites.Single().Id, _ownerId)).IsSuccess.Should().BeTrue();
        await InviteAsync("newhire@club.ch");

        _emailedPresets.Should().Equal("read_only", "read_only", null);
        AccountEmailContent.WorkspaceInvitation("founder@club.ch", "Pavillon 46", "Manager", _acceptUrls[0], _emailedPresets[0])
            .Text.Should().Contain("You'll join as: Read-only");
    }

    [Fact]
    public async Task AnInvitationWithoutAPresetStillJoinsAsAMember_AndAnUnknownPresetIsRefused()
    {
        var token = await InviteAsync("newhire@club.ch");
        var newHire = Account("newhire@club.ch", confirmed: true);
        (await _invites.AcceptInviteAsync(token, newHire)).IsSuccess.Should().BeTrue();
        var joined = _db.OrganizationMembers.AsNoTracking().Single(m => m.OrganizationId == _orgId && m.UserId == newHire);
        (joined.Role, joined.PermissionPreset).Should().Be((OrgMemberRole.Member, (string?)null), "as invitations always did");

        foreach (var preset in new[] { "owner", "superuser" })
        {
            var refused = await _invites.CreateInviteAsync(_orgId, _ownerId, new CreateInviteRequest { Email = $"{preset}@club.ch", Preset = preset });
            refused.Error.Code.Should().Be("Invite.UnknownPreset", $"\"{preset}\" is not a preset anyone can be invited with");
        }
    }

    [Fact]
    public async Task NobodyInvitesSomeoneToMoreThanTheyCanDo()
    {
        // A manager whose own permissions were narrowed to the team alone may invite a read-only
        // person, but not a Manager, who could do more than they can.
        var manager = Account("lead@club.ch", confirmed: true);
        _db.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = _orgId, UserId = manager, Role = OrgMemberRole.Manager, PermissionPreset = "manager",
            Permissions = MemberPermissions.Format(new HashSet<string> { MemberPermissions.ManageMembers, MemberPermissions.SeeAllDeals }), JoinedAtUtc = DateTime.UtcNow,
        });
        _db.SaveChanges();

        (await _invites.CreateInviteAsync(_orgId, manager, new CreateInviteRequest { Email = "founder@club.ch", Preset = "read_only" })).IsSuccess.Should().BeTrue();
        (await _invites.CreateInviteAsync(_orgId, manager, new CreateInviteRequest { Email = "boss@club.ch", Preset = "manager" })).Error.Code
            .Should().Be(DomainErrors.Permission.MoreThanYourOwn.Code);
    }

    [Fact]
    public async Task ANewerInvitationToTheSameAddressEndsTheOlderOne()
    {
        var older = await InviteAsync("newhire@club.ch", "manager");
        var newer = await InviteAsync(" NewHire@Club.ch ", "read_only");
        var newHire = Account("newhire@club.ch", confirmed: true);

        (await OpenPresetsAsync()).Should().Equal(new[] { "read_only" }, "the newest is the one that counts");
        (await _invites.ListMyPendingInvitesAsync(newHire)).Value.Select(i => i.Preset).Should().Equal("read_only");
        (await _invites.AcceptInviteAsync(older, newHire)).Error.Should().Be(DomainErrors.Invite.Expired, "its link is answered as one that has run out");
        IsMember(newHire).Should().BeFalse();

        (await _invites.AcceptInviteAsync(newer, newHire)).IsSuccess.Should().BeTrue();
        PresetOf(newHire).Should().Be("read_only");
    }

    [Fact]
    public async Task ANewerInvitationThatCannotBeEmailedLeavesTheOlderOneOpen()
    {
        var older = await InviteAsync("newhire@club.ch");
        var newHire = Account("newhire@club.ch", confirmed: true);
        _mailGoesOut = false;

        (await _invites.CreateInviteAsync(_orgId, _ownerId, new CreateInviteRequest { Email = "newhire@club.ch" })).IsFailure.Should().BeTrue();

        (await _invites.AcceptInviteAsync(older, newHire)).IsSuccess.Should().BeTrue("nothing replaced the link the invitee has");
    }

    [Fact]
    public async Task OnlyOneToTheSameAddressInTheSameWorkspaceEndsAnInvitation()
    {
        var elsewhere = Guid.NewGuid();
        _db.Organizations.Add(new Organization { Id = elsewhere, Name = "Lakeside", OwnerUserId = _ownerId, CreatedAtUtc = DateTime.UtcNow });
        _db.SaveChanges();
        var theirs = OpenBeside("newhire@club.ch", organizationId: elsewhere);
        var colleague = await InviteAsync("colleague@club.ch");

        await InviteAsync("newhire@club.ch");
        await InviteAsync("newhire@club.ch");

        (await _invites.AcceptInviteAsync(colleague, Account("colleague@club.ch", confirmed: true))).IsSuccess.Should().BeTrue("another address");
        (await _invites.AcceptInviteAsync(theirs, Account("newhire@club.ch", confirmed: true))).IsSuccess.Should().BeTrue("another workspace");
    }

    [Fact]
    public async Task AcceptingOneInvitationEndsTheOthersToThatAddress()
    {
        var other = OpenBeside("NewHire@club.ch", "manager");
        var one = OpenBeside("newhire@club.ch", "read_only");
        var newHire = Account("newhire@club.ch", confirmed: true);

        (await _invites.AcceptInviteAsync(one, newHire)).IsSuccess.Should().BeTrue();

        (await _invites.AcceptInviteAsync(other, newHire)).Error.Should().Be(DomainErrors.Invite.Expired);
        (await OpenPresetsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task ResendingOneInvitationEndsTheOthersToThatAddress()
    {
        var other = OpenBeside("newhire@club.ch", "manager");
        var one = OpenBeside("newhire@club.ch", "read_only");
        var newHire = Account("newhire@club.ch", confirmed: true);

        (await _invites.ResendInviteAsync(InviteOf(one), _ownerId)).IsSuccess.Should().BeTrue();

        (await _invites.AcceptInviteAsync(other, newHire)).Error.Should().Be(DomainErrors.Invite.Expired);
        (await OpenPresetsAsync()).Should().Equal("read_only");
    }

    [Fact]
    public async Task AnInvitationThatEndsWhileItIsBeingAcceptedLetsNobodyJoin()
    {
        var token = OpenBeside("newhire@club.ch");
        var repository = new InviteRepository(_db);
        await repository.EndAsync(_orgId, "NewHire@club.ch");

        (await repository.TryClaimAsync(InviteOf(token), Account("newhire@club.ch", confirmed: true))).Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SomeoneTakenOutOfTheWorkspaceComesBackWithANewInvitationOnly(bool handingTheirWorkOver)
    {
        var rep = Account("rep@club.ch", confirmed: true);
        (await _invites.AcceptInviteAsync(await InviteAsync("rep@club.ch", "sales_rep"), rep)).IsSuccess.Should().BeTrue();
        var stillOpen = OpenBeside("Rep@club.ch", "manager");

        var organizations = new OrganizationRepository(_db);
        if (handingTheirWorkOver) await organizations.RemoveMemberAsync(_orgId, rep, _ownerId, _ownerId);
        else await organizations.RemoveMemberAsync(_orgId, rep);

        (await OpenPresetsAsync()).Should().BeEmpty();
        (await _invites.AcceptInviteAsync(stillOpen, rep)).Error.Should().Be(DomainErrors.Invite.Expired);
        IsMember(rep).Should().BeFalse();

        (await _invites.AcceptInviteAsync(await InviteAsync("rep@club.ch", "read_only"), rep)).IsSuccess.Should().BeTrue();
        PresetOf(rep).Should().Be("read_only");
    }
}

