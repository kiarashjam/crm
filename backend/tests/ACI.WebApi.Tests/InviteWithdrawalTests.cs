using System.Net;
using System.Text.Json;
using ACI.Domain.Entities;
using ACI.Domain.Enums;
using ACI.WebApi.Tests.Helpers;
using static ACI.WebApi.Tests.Helpers.Workspaces;

namespace ACI.WebApi.Tests;

/// <summary>
/// Taking an invitation back (DELETE /api/invites/{id}): whoever manages the team ends an open
/// invitation, and its link is answered from then on as one that has run out.
/// </summary>
/// <remarks>When an invitation ends by itself is in <see cref="InviteAcceptanceTests"/>.</remarks>
public class InviteWithdrawalTests
{
    private const string Invitee = "newhire@club.ch";

    private sealed record Club(HttpClient Owner, Guid Org, Guid Invite);

    /// <summary>A workspace with one open invitation in it, sent like any other.</summary>
    private static async Task<Club> ClubAsync(Mailbox mail)
    {
        var (owner, ownerId) = await SignInAsync(mail, "manager@club.ch");
        var org = await CreateAsync(mail, ownerId, "Pavillon 46");
        var invited = await owner.In(org).PostAsync($"/api/invites/{org}", Body(new { email = Invitee }));
        invited.StatusCode.Should().Be(HttpStatusCode.OK, await invited.Content.ReadAsStringAsync());
        return new Club(owner, org, (await Json(invited)).GetProperty("id").GetGuid());
    }

    /// <summary>The invited person's account, which has confirmed its address.</summary>
    private static async Task<HttpClient> InviteeAsync(Mailbox mail)
    {
        var (invitee, _) = await SignInAsync(mail, Invitee);
        (await mail.CreateClient().PostAsync("/api/auth/verify-email", Body(new { token = mail.Token("verify", Invitee) }))).StatusCode.Should().Be(HttpStatusCode.OK);
        return invitee;
    }

    private static async Task<JsonElement> Json(HttpResponseMessage res) => JsonDocument.Parse(await res.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task<int> OpenAsync(HttpClient client, string address) => (await Json(await client.GetAsync(address))).GetArrayLength();

    /// <summary>A refusal as it is given: the status, the error's code and its words.</summary>
    private static async Task<(HttpStatusCode Status, string? Code, string? Words)> RefusalAsync(HttpResponseMessage res)
    {
        var body = await res.Content.ReadAsStringAsync();
        if (body.Length == 0) return (res.StatusCode, null, null);
        var problem = JsonDocument.Parse(body).RootElement;
        string? Text(string name) => problem.TryGetProperty(name, out var value) ? value.GetString() : null;
        return (res.StatusCode, Text("errorCode"), Text("detail"));
    }

    [Fact]
    public async Task AnInvitationTakenBackIsGoneFromTheLists_AndItsLinkHasRunOut()
    {
        await using var mail = new Mailbox();
        var club = await ClubAsync(mail);
        var invitee = await InviteeAsync(mail);
        (await OpenAsync(club.Owner, $"/api/invites/organization/{club.Org}")).Should().Be(1);
        (await OpenAsync(invitee, "/api/invites/pending")).Should().Be(1);

        (await club.Owner.DeleteAsync($"/api/invites/{club.Invite}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await OpenAsync(club.Owner, $"/api/invites/organization/{club.Org}")).Should().Be(0);
        (await OpenAsync(invitee, "/api/invites/pending")).Should().Be(0);
        var accept = await RefusalAsync(await invitee.PostAsync("/api/invites/accept", Body(new { token = mail.Token("invite", Invitee) })));
        (accept.Status, accept.Code).Should().Be((HttpStatusCode.BadRequest, "Invite.Expired"));
        (await mail.Services.Read(db => db.OrganizationMembers.Count(m => m.OrganizationId == club.Org))).Should().Be(1, "only the owner");

        (await club.Owner.DeleteAsync($"/api/invites/{club.Invite}")).StatusCode.Should().Be(HttpStatusCode.NoContent, "it has ended already");
        // They can be invited again.
        (await club.Owner.PostAsync($"/api/invites/{club.Org}", Body(new { email = Invitee }))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await OpenAsync(invitee, "/api/invites/pending")).Should().Be(1);
    }

    [Fact]
    public async Task SomeoneWhoDoesNotManageTheTeamTakesNoneBack()
    {
        await using var mail = new Mailbox();
        var club = await ClubAsync(mail);
        var (rep, repId) = await SignInAsync(mail, "rep@club.ch");
        await AddMemberAsync(mail, club.Org, repId, OrgMemberRole.Member);

        (await rep.In(club.Org).DeleteAsync($"/api/invites/{club.Invite}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await OpenAsync(club.Owner, $"/api/invites/organization/{club.Org}")).Should().Be(1);
    }

    [Fact]
    public async Task AnInvitationOfAnotherWorkspaceAnswersAsOneThatDoesNotExist()
    {
        await using var mail = new Mailbox();
        var club = await ClubAsync(mail);
        var (other, otherId) = await SignInAsync(mail, "owner@lakeside.ch");
        other.In(await CreateAsync(mail, otherId, "Lakeside"));

        var theirs = await RefusalAsync(await other.DeleteAsync($"/api/invites/{club.Invite}"));

        (theirs.Status, theirs.Code).Should().Be((HttpStatusCode.NotFound, "Invite.NotFound"));
        theirs.Should().Be(await RefusalAsync(await other.DeleteAsync($"/api/invites/{Guid.NewGuid()}")));
        (await OpenAsync(club.Owner, $"/api/invites/organization/{club.Org}")).Should().Be(1);
    }

    [Fact]
    public async Task AnInvitationThatWasAcceptedIsNotTakenBack()
    {
        // Whoever joined with it is on the team, and is taken out there.
        await using var mail = new Mailbox();
        var club = await ClubAsync(mail);
        var (_, joinedId) = await SignInAsync(mail, Invitee);
        await using (var db = mail.Services.EveryWorkspace())
        {
            var invite = db.Invites.Single(i => i.Id == club.Invite);
            (invite.AcceptedByUserId, invite.AcceptedAtUtc) = (joinedId, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        var answer = await RefusalAsync(await club.Owner.DeleteAsync($"/api/invites/{club.Invite}"));

        (answer.Status, answer.Code).Should().Be((HttpStatusCode.Conflict, "Invite.AlreadyAccepted"));
    }

    [Fact]
    public async Task SomeoneTakenOffTheTeamHasNoOpenInvitationLeft()
    {
        // Invited, then put on the team by their address: the invitation was still open.
        await using var mail = new Mailbox();
        var club = await ClubAsync(mail);
        var invitee = await InviteeAsync(mail);
        var added = await club.Owner.PostAsync($"/api/organizations/{club.Org}/members", Body(new { email = Invitee, role = 3 }));
        added.StatusCode.Should().Be(HttpStatusCode.OK, await added.Content.ReadAsStringAsync());
        var member = await mail.Services.Read(db => db.Users.Single(u => u.Email == Invitee).Id);

        (await club.Owner.DeleteAsync($"/api/organizations/{club.Org}/members/{member}")).StatusCode.Should().Be(HttpStatusCode.OK);

        (await OpenAsync(club.Owner, $"/api/invites/organization/{club.Org}")).Should().Be(0);
        var accept = await RefusalAsync(await invitee.PostAsync("/api/invites/accept", Body(new { token = mail.Token("invite", Invitee) })));
        accept.Code.Should().Be("Invite.Expired");
    }
}
