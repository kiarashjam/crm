using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Common;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ACI.WebApi.Controllers;

/// <summary>
/// A newsletter to chosen leads from the Leads page, inviting each to book a meeting on the
/// workspace's website with a link and a code of their own.
/// </summary>
[ApiController]
[Route("api/leads/newsletter")]
[Authorize]
[WorkspaceRequired]
[Produces("application/json")]
[InModule(WorkspaceModules.Sales)]
public class LeadNewsletterController : ControllerBase
{
    private readonly ILeadNewsletterService _newsletters;
    private readonly ICurrentUserService _currentUser;

    public LeadNewsletterController(ILeadNewsletterService newsletters, ICurrentUserService currentUser)
    {
        _newsletters = newsletters;
        _currentUser = currentUser;
    }

    /// <summary>Whether each lead can be given a booking link here (and if not, why), who it goes out as, and its fields.</summary>
    [HttpGet("setup")]
    public async Task<ActionResult<NewsletterSetupDto>> Setup(CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _newsletters.SetupAsync(org, userId, ct)).ToActionResult();
    }

    /// <summary>The invitation letter the workspace saved (its pictures and words), for the dialog to open with; none: null.</summary>
    [HttpGet("letter")]
    public async Task<ActionResult<NewsletterLetterDto>> Letter(CancellationToken ct)
    {
        if (_currentUser.UserId is null || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _newsletters.LetterAsync(org, ct)).ToActionResult();
    }

    /// <summary>Saves the letter for the workspace, so everyone's dialog opens with it. A null letter forgets it.</summary>
    [HttpPut("letter")]
    [Requires(MemberPermissions.EditRecords)]
    [RequestSizeLimit(256 * 1024)]
    public async Task<ActionResult<NewsletterLetterDto>> SaveLetter([FromBody] NewsletterLetterRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _newsletters.SaveLetterAsync(org, userId, request, ct)).ToActionResult();
    }

    /// <summary>Who a newsletter with these filters would reach now, and who is left out and why: the counts the send keeps to.</summary>
    [HttpPost("audience")]
    [RequestSizeLimit(64 * 1024)]
    public async Task<ActionResult<NewsletterAudienceDto>> Audience([FromBody] NewsletterAudienceRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is null || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _newsletters.AudienceAsync(org, request, ct)).ToActionResult();
    }

    /// <summary>The email as one lead will read it, its booking link a test one.</summary>
    [HttpPost("preview")]
    [RequestSizeLimit(512 * 1024)]
    public async Task<ActionResult<NewsletterPreviewDto>> Preview([FromBody] NewsletterEmailRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _newsletters.PreviewAsync(org, userId, request, ct)).ToActionResult();
    }

    /// <summary>The email as the preview shows it, marked as a test, to the address given, or the caller's own.</summary>
    [HttpPost("test")]
    [Requires(MemberPermissions.EditRecords)]
    [EnableRateLimiting("composed-email")]
    [RequestSizeLimit(512 * 1024)]
    public async Task<ActionResult<NewsletterTestDto>> Test([FromBody] NewsletterTestRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _newsletters.SendTestAsync(org, userId, request, ct)).ToActionResult();
    }

    /// <summary>
    /// Queues one email per lead the filters choose, through the outbox, at a steady rate. The
    /// same sendId sent again (a double click, a retry) sends nothing more and answers with the first send.
    /// </summary>
    [HttpPost("send")]
    [Requires(MemberPermissions.EditRecords)]
    [EnableRateLimiting("composed-email")]
    [RequestSizeLimit(512 * 1024)]
    public async Task<ActionResult<NewsletterSendDto>> Send([FromBody] NewsletterSendRequest request, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _newsletters.SendAsync(org, userId, request, ct)).ToActionResult();
    }
}

/// <summary>
/// The meetings a lead asked for on the workspace's website, on the lead's page: what was
/// asked for, and the team's answer to a request, which the website is told (it confirms the
/// meeting to the person, or asks them to choose another time).
/// </summary>
[ApiController]
[Route("api/leads")]
[Authorize]
[WorkspaceRequired]
[Produces("application/json")]
[InModule(WorkspaceModules.Sales)]
public class LeadMeetingsController : ControllerBase
{
    private readonly IMeetingBookingService _meetings;
    private readonly ICurrentUserService _currentUser;
    private readonly IWorkspaceRecords _records;
    private readonly IAuditService _audit;

    public LeadMeetingsController(IMeetingBookingService meetings, ICurrentUserService currentUser, IWorkspaceRecords records, IAuditService audit)
    {
        _meetings = meetings;
        _currentUser = currentUser;
        _records = records;
        _audit = audit;
    }

    /// <summary>The lead's meetings from the website, the latest asked for first.</summary>
    [HttpGet("{leadId:guid}/meetings")]
    public async Task<ActionResult<IReadOnlyList<LeadMeetingDto>>> ForLead(Guid leadId, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        return (await _meetings.ForLeadAsync(org, userId, leadId, ct)).ToActionResult();
    }

    /// <summary>Approves a request: the website confirms the meeting to the person by email.</summary>
    [HttpPost("meetings/{id:guid}/approve")]
    [Requires(MemberPermissions.EditRecords)]
    public Task<ActionResult<MeetingDecisionDto>> Approve(Guid id, CancellationToken ct) => Decide(id, approve: true, ct);

    /// <summary>Declines a request: the website frees the time and asks the person to choose another.</summary>
    [HttpPost("meetings/{id:guid}/decline")]
    [Requires(MemberPermissions.EditRecords)]
    public Task<ActionResult<MeetingDecisionDto>> Decline(Guid id, CancellationToken ct) => Decide(id, approve: false, ct);

    private async Task<ActionResult<MeetingDecisionDto>> Decide(Guid id, bool approve, CancellationToken ct)
    {
        if (_currentUser.UserId is not { } userId || _currentUser.CurrentOrganizationId is not { } org) return Unauthorized();
        var decided = await _meetings.DecideAsync(org, userId, id, approve, ct);
        if (AssistantSession.Of(User) != null && decided is { IsSuccess: true, Value: { Already: false, Meeting.LeadId: var lead } })
        {
            var names = await _records.NamesAsync("lead", [lead], userId, org, CancellationToken.None);
            await _audit.ClaudeChangedAsync(_currentUser, "lead", lead, names.GetValueOrDefault(lead), approve ? "Meeting approved" : "Meeting declined");
        }
        return decided.ToActionResult();
    }
}

/// <summary>
/// Where the workspace's website reports a meeting a lead asked for, the team's answer to it
/// when given on the website, or its cancellation: anonymous, and proven by its signature
/// with the workspace's onboarding secret (X-Cadence-Timestamp and X-Cadence-Signature-256,
/// as the CRM signs its own handoffs).
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/public")]
[Produces("application/json")]
public class PublicMeetingsController : ControllerBase
{
    private readonly IMeetingBookingService _meetings;
    public PublicMeetingsController(IMeetingBookingService meetings) => _meetings = meetings;

    [HttpPost("meetings")]
    [EnableRateLimiting("public-meetings")]
    [RequestSizeLimit(16 * 1024)]
    public async Task<ActionResult<MeetingReportReceipt>> Report(CancellationToken ct)
    {
        // The signature is over the body as sent, so it is read as it came, not as bound.
        string body;
        using (var reader = new StreamReader(Request.Body, System.Text.Encoding.UTF8))
            body = await reader.ReadToEndAsync(ct);
        var result = await _meetings.ReportAsync(
            body,
            Request.Headers[ACI.Application.Common.WebhookSigning.TimestampHeader].ToString(),
            Request.Headers[ACI.Application.Common.WebhookSigning.SignatureHeader].ToString(),
            ct);
        // Who is refused is told nothing more: not whether the workspace exists, nor what was wrong.
        if (result.IsFailure && result.Error.Code == "General.Unauthorized") return Unauthorized();
        return result.ToActionResult();
    }
}
