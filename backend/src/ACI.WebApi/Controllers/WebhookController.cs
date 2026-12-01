using System.Security.Cryptography;
using System.Text;
using ACI.Application;
using ACI.Application.Common;
using ACI.Application.Common.I18n;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.Domain.Entities;
using ACI.WebApi.Extensions;
using ACI.WebApi.Filters;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ACI.WebApi.Controllers;

/// <summary>
/// Handles webhook endpoints for external integrations.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Produces("application/json")]
[ActsForRouteOrganization("organizationId")]
public class WebhookController : ControllerBase
{
    private readonly ILeadService _leadService;
    private readonly ICompanyService _companyService;
    private readonly IOrganizationService _organizationService;
    private readonly ICurrentUserService _currentUser;
    private readonly ILeadOpsService _leadOps;
    private readonly AuthAttemptLimiter _attempts;
    private readonly ITenantContext _tenant;

    /// <summary>
    /// Wrong webhook passwords allowed from one caller to one workspace in one window
    /// before that caller is refused for a while. A sender with the right password never
    /// gets near it, and a stranger guessing locks out only themselves.
    /// </summary>
    internal const int MaxWrongWebhookPasswords = 10;

    /// <summary>
    /// Wrong webhook passwords allowed for one workspace from all callers together: the
    /// ceiling for guessing spread over many addresses. High enough that one person
    /// cannot close the club's form by sending a few bad posts, which a per-workspace
    /// limit of ten let anyone do with nothing but the workspace id.
    /// </summary>
    internal const int MaxWrongWebhookPasswordsPerWorkspace = 200;

    /// <summary>
    /// Initializes a new instance of the WebhookController.
    /// </summary>
    public WebhookController(
        ILeadService leadService,
        ICompanyService companyService,
        IOrganizationService organizationService,
        ICurrentUserService currentUser,
        ILeadOpsService leadOps,
        AuthAttemptLimiter attempts,
        ITenantContext tenant)
    {
        _leadService = leadService;
        _companyService = companyService;
        _organizationService = organizationService;
        _currentUser = currentUser;
        _leadOps = leadOps;
        _attempts = attempts;
        _tenant = tenant;
    }

    /// <summary>
    /// Creates a lead via webhook using API key authentication.
    /// </summary>
    /// <param name="request">The lead creation request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The created lead.</returns>
    /// <remarks>
    /// Requires X-Api-Key header with a valid organization API key.
    /// </remarks>
    /// <response code="201">Lead created successfully.</response>
    /// <response code="400">Invalid request data.</response>
    /// <response code="401">Missing or invalid API key.</response>
    /// <response code="500">Failed to create lead.</response>
    [HttpPost("leads")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(LeadDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(object), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<LeadDto>> CreateLeadViaWebhook(
        [FromBody] WebhookLeadRequest request,
        CancellationToken ct)
    {
        if (!Request.Headers.TryGetValue("X-Api-Key", out var apiKeyHeader) || string.IsNullOrEmpty(apiKeyHeader))
            return Unauthorized(new { error = "Missing or invalid X-Api-Key header" });

        var apiKey = apiKeyHeader.ToString().Trim();
        if (string.IsNullOrEmpty(apiKey))
            return Unauthorized(new { error = "Invalid X-Api-Key header" });

        var organization = await _organizationService.GetByApiKeyAsync(apiKey, ct);
        if (organization == null)
            return Unauthorized(new { error = "Invalid API key" });

        return await CreateLeadForOrganizationAsync(organization, request, ct);
    }

    /// <summary>
    /// Creates a lead via JSON webhook using organization id and shared password (header or body field).
    /// </summary>
    /// <remarks>
    /// Send <c>X-Webhook-Password</c> or include <c>webhookPassword</c> in the JSON body.
    /// If no custom password is stored for the organization, the default password applies.
    /// </remarks>
    [HttpPost("organizations/{organizationId:guid}/leads")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(LeadDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(object), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(object), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(object), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(object), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(object), StatusCodes.Status500InternalServerError)]
    public async Task<ActionResult<LeadDto>> CreateLeadViaWebhookWithPassword(
        Guid organizationId,
        [FromBody] WebhookLeadRequest request,
        CancellationToken ct)
    {
        var organization = await _organizationService.GetByIdUnauthenticatedAsync(organizationId, ct);
        if (organization == null)
            return NotFound(new { error = "Organization not found" });

        var headerPassword = Request.Headers.TryGetValue("X-Webhook-Password", out var h) ? h.ToString().Trim() : null;
        var provided = !string.IsNullOrEmpty(headerPassword)
            ? headerPassword
            : request.WebhookPassword?.Trim();

        if (string.IsNullOrEmpty(provided))
            return Unauthorized(new { error = "Missing X-Webhook-Password header or webhookPassword in JSON body" });

        if (string.IsNullOrEmpty(organization.WebhookPassword))
            return Unauthorized(new { error = "This workspace has no webhook password. Set one in Settings before using this address." });

        // The address is public and the password is the only thing guarding it, so
        // guesses are counted per caller and, with a much higher ceiling, per workspace.
        // While blocked even the right password is refused: answering it differently
        // would let the guessing carry on. The caller is the connection address; see
        // the note on IPs behind Azure in Program.cs.
        var caller = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var callerKey = AuthAttemptLimiter.WebhookPassword(organization.Id, caller);
        var workspaceKey = AuthAttemptLimiter.WebhookPassword(organization.Id);
        if (_attempts.IsBlocked(callerKey, MaxWrongWebhookPasswords)
            || _attempts.IsBlocked(workspaceKey, MaxWrongWebhookPasswordsPerWorkspace))
            return StatusCode(StatusCodes.Status429TooManyRequests,
                new { error = "Too many wrong webhook passwords. Wait 15 minutes, then try again." });

        var expected = organization.WebhookPassword;

        // Constant-time comparison to avoid leaking password length / prefix via timing.
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var providedBytes = Encoding.UTF8.GetBytes(provided);
        if (expectedBytes.Length != providedBytes.Length ||
            !CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
        {
            _attempts.Record(callerKey);
            _attempts.Record(workspaceKey);
            return Unauthorized(new { error = "Invalid webhook password" });
        }

        return await CreateLeadForOrganizationAsync(organization, request, ct);
    }

    private async Task<ActionResult<LeadDto>> CreateLeadForOrganizationAsync(
        Organization organization,
        WebhookLeadRequest request,
        CancellationToken ct)
    {
        // A person, or an establishment where the workspace takes them. A workspace of
        // people only (a club) refuses establishments here as everywhere else.
        var kind = LeadKindRules.Resolve(request.Kind, organization.LeadKinds);
        if (kind.IsFailure)
            return kind.Error.ToProblemResult();
        var establishment = kind.Value == LeadKinds.Establishment;

        if (string.IsNullOrWhiteSpace(request.Name) || (!establishment && string.IsNullOrWhiteSpace(request.Email)))
            return BadRequest(new { error = establishment ? "Name is required" : "Name and Email are required" });

        var email = request.Email?.Trim() ?? "";
        if (email.Length > 0 && (!email.Contains('@') || email.Length < 3))
            return BadRequest(new { error = "Invalid email format" });

        // Nobody signs in here: the key or password named the workspace, and the lead is
        // written as its owner, so everything below reads and writes as that workspace.
        using var acting = _tenant.ActFor(organization.Id, organization.OwnerUserId);

        // A returning prospect. Since #57 the lead service refuses a second open lead
        // with the same email, and this endpoint turned that refusal into a 500 —
        // so senders like Zapier retried, the inquiry was lost, and the company
        // created just below was orphaned on every attempt. The inquiry now goes on
        // the lead they already have, before anything else is written.
        var source = string.IsNullOrWhiteSpace(request.Source) ? "webhook" : request.Source.Trim();
        if (source.Length > 64) source = source[..64];
        var summary = string.Join("\n", new[]
        {
            $"Name: {request.Name.Trim()}",
            email.Length == 0 ? null : $"Email: {email}",
            string.IsNullOrWhiteSpace(request.Phone) ? null : $"Phone: {request.Phone.Trim()}",
            string.IsNullOrWhiteSpace(request.CompanyName) ? null : $"Company: {request.CompanyName.Trim()}",
            !establishment || string.IsNullOrWhiteSpace(request.City) ? null : $"City: {request.City.Trim()}",
            !establishment || string.IsNullOrWhiteSpace(request.ContactPersonName) ? null : $"Contact person: {request.ContactPersonName.Trim()}",
            !establishment || string.IsNullOrWhiteSpace(request.ContactPersonEmail) ? null : $"Contact person email: {request.ContactPersonEmail.Trim()}",
            Referral(request),
        }.Where(line => line != null));
        // Who referred them, as a contact here, so the lead shows "Referred by" and they are credited.
        var referrer = await _leadService.ReferrerContactAsync(organization.OwnerUserId, organization.Id, request.ReferredBy, request.ReferrerEmail, ct);
        var existingId = establishment
            ? await _leadOps.AttachEstablishmentInquiryAsync(organization.Id, organization.OwnerUserId, request.Name.Trim(), request.City, email, source, summary, ct)
            : await _leadOps.AttachInquiryAsync(organization.Id, organization.OwnerUserId, email, source, summary, ct);
        // One of Cadence's languages, or nothing: an unknown one leaves the workspace's.
        var language = AppLanguages.Normalise(request.Language);
        if (existingId is Guid openLead && (referrer != null || language != null))
        {
            var open = await _leadService.GetByIdAsync(openLead, organization.OwnerUserId, organization.Id, ct);
            if (referrer is Guid referredBy && open.IsSuccess)
            {
                // An open lead keeps the referrer it has; one with none takes this one.
                if (open.Value.ReferredByContactId == null)
                    await _leadService.SetReferralAsync(openLead, organization.OwnerUserId, organization.Id, referredBy, ct);
                // Someone else referred them too. The website accepts every referral without a
                // word to the member; the team decides who gets the credit, so the first keeps it
                // and the other is written on the lead for them to see. The same one again: nothing new.
                else if (open.Value.ReferredByContactId != referredBy && Referral(request, "Also referred by") is { } also)
                    await _leadOps.NoteAnotherReferrerAsync(organization.Id, organization.OwnerUserId, openLead, also, ct);
            }
            // And the language the team set, or an earlier sign-up gave it; one with none takes this one.
            if (language != null && open.IsSuccess && open.Value.Language == null)
                await _leadService.UpdateAsync(openLead, organization.OwnerUserId, organization.Id, new UpdateLeadRequest { Language = language }, ct);
        }
        if (existingId != null)
            return Ok(new { id = existingId, duplicate = true, message = establishment
                ? "An open lead for this establishment already exists; the inquiry was added to it."
                : "An open lead with this email already exists; the inquiry was added to it." });

        // A referral for someone already the workspace's own (a member, a converted lead): no
        // second lead for them, which the team would take for a newcomer and might even credit.
        // The referral is noted where they are. Any other inquiry from them is a new lead, as before.
        if (!establishment && email.Length > 0 && Referral(request) is { } referral
            && await _leadOps.RecordReferralOfKnownPersonAsync(organization.Id, organization.OwnerUserId, email, referral, ct) is { } known)
            return Ok(new
            {
                id = known.LeadId, memberId = known.MemberId, duplicate = true,
                message = known.MemberId != null
                    ? "This person is already a member, so no lead was made; the referral is noted on their record."
                    : "This person's lead was already converted, so no lead was made; the referral is noted on it.",
            });

        // An establishment is its own company, found or made by the lead service; the
        // company name is for a person's employer.
        Guid? companyId = null;
        if (!establishment && !string.IsNullOrWhiteSpace(request.CompanyName))
        {
            var companyRequest = new CreateCompanyRequest { Name = request.CompanyName.Trim() };
            var companyResult = await _companyService.CreateAsync(organization.OwnerUserId, organization.Id, companyRequest, ct);
            if (companyResult.IsSuccess)
                companyId = companyResult.Value.Id;
        }

        var leadRequest = new CreateLeadRequest
        {
            Kind = kind.Value,
            Name = request.Name.Trim(),
            Email = email,
            Phone = request.Phone?.Trim(),
            Language = language,
            CompanyId = companyId,
            Source = source,
            Status = "New",
            Country = request.Country?.Trim(),
            EstablishmentType = establishment ? request.EstablishmentType : null,
            AddressLine = establishment ? request.AddressLine : null,
            PostalCode = establishment ? request.PostalCode : null,
            City = establishment ? request.City : null,
            Website = establishment ? request.Website : null,
            Seats = establishment ? request.Seats : null,
            ContactPersonName = establishment ? request.ContactPersonName : null,
            ContactPersonRole = establishment ? request.ContactPersonRole : null,
            ContactPersonEmail = establishment ? request.ContactPersonEmail : null,
            ContactPersonPhone = establishment ? request.ContactPersonPhone : null,
            ReferredByContactId = referrer,
            Description = Referral(request),
        };

        var leadResult = await _leadService.CreateAsync(organization.OwnerUserId, organization.Id, leadRequest, ct);

        if (leadResult.IsFailure)
            return leadResult.Error.ToProblemResult();

        return CreatedAtAction(nameof(CreateLeadViaWebhook), new { id = leadResult.Value.Id }, leadResult.Value);
    }

    /// <summary>"Referred by Anna Muster (anna@…) · code PAV-7KQ", from what the sender said, or null.</summary>
    /// <param name="request">What the website sent.</param>
    /// <param name="lead">The words before who it was: "Referred by", "Also referred by".</param>
    private static string? Referral(WebhookLeadRequest request, string lead = "Referred by")
    {
        var name = request.ReferredBy?.Trim();
        var email = request.ReferrerEmail?.Trim();
        var code = request.ReferralCode?.Trim();
        if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(email) && string.IsNullOrEmpty(code)) return null;
        var who = string.IsNullOrEmpty(name) ? email : string.IsNullOrEmpty(email) ? name : $"{name} ({email})";
        return string.Join(" · ", new[] { who == null ? null : $"{lead} {who}", string.IsNullOrEmpty(code) ? null : $"referral code {code}" }
            .Where(part => part != null));
    }

    /// <summary>
    /// Gets webhook information (URL and API key status) for an organization.
    /// </summary>
    [HttpGet("organizations/{organizationId:guid}")]
    [Authorize]
    [ProducesResponseType(typeof(WebhookInfoDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WebhookInfoDto>> GetWebhookInfo(
        Guid organizationId,
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();

        try
        {
            var result = await _organizationService.GetWebhookInfoAsync(organizationId, userId.Value, ct);

            if (result.IsFailure)
                return result.ToActionResult();

            var scheme = Request.Scheme;
            var host = Request.Host.Value;
            var infoWithUrl = result.Value with
            {
                WebhookUrl = $"{scheme}://{host}/api/webhook/leads",
                PasswordWebhookUrl = $"{scheme}://{host}/api/webhook/organizations/{organizationId}/leads"
            };

            return Ok(infoWithUrl);
        }
        catch (UnauthorizedAccessException)
        {
            return Forbid();
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    /// <summary>
    /// Generates or regenerates a webhook API key for an organization.
    /// </summary>
    [HttpPost("organizations/{organizationId:guid}/generate-key")]
    [Authorize]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<object>> GenerateApiKey(
        Guid organizationId,
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();

        var result = await _organizationService.GenerateWebhookApiKeyAsync(organizationId, userId.Value, ct);
        // Not result.ToActionResult(): that is an ActionResult<string>, which this
        // ActionResult<object> action would wrap as a value and send back as 200.
        if (result.IsFailure)
            return result.Error.ToProblemResult();

        return Ok(new { apiKey = result.Value });
    }

    /// <summary>
    /// Generates the workspace's MCP key (takes managing the workspace's settings), replacing any earlier one.
    /// It is returned once; only its hash is stored. The lead webhook key does not open /mcp.
    /// </summary>
    [HttpPost("organizations/{organizationId:guid}/generate-mcp-key")]
    [Authorize]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<object>> GenerateMcpApiKey(Guid organizationId, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();

        var result = await _organizationService.GenerateMcpApiKeyAsync(organizationId, userId.Value, ct);
        // Not result.ToActionResult(): that is an ActionResult<string>, which this
        // ActionResult<object> action would wrap as a value and send back as 200.
        if (result.IsFailure)
            return result.Error.ToProblemResult();

        return Ok(new { apiKey = result.Value });
    }

    /// <summary>
    /// Sets or clears the shared JSON webhook password (takes managing the workspace's settings). Empty body clears to the default.
    /// </summary>
    [HttpPut("organizations/{organizationId:guid}/webhook-password")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> UpdateWebhookPassword(
        Guid organizationId,
        [FromBody] UpdateWebhookPasswordRequest? body,
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();

        var result = await _organizationService.UpdateWebhookPasswordAsync(
            organizationId,
            userId.Value,
            body?.Password,
            ct);

        return result.ToNoContentResult();
    }

    /// <summary>
    /// The latest events posted, or still to be posted, to the workspace's address, with
    /// what the receiver answered (takes managing the workspace's settings). Delivery used to be one post with
    /// no record; a failure was a log line and the event was gone.
    /// </summary>
    [HttpGet("organizations/{organizationId:guid}/deliveries")]
    [Authorize]
    public async Task<ActionResult<IReadOnlyList<WebhookDeliveryDto>>> Deliveries(
        Guid organizationId,
        [FromServices] IOutbox outbox,
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        return (await outbox.WebhookDeliveriesAsync(organizationId, userId.Value, ct)).ToActionResult();
    }

    /// <summary>Where Cadence posts lead.created, deal.stage_changed, and deal.won. An empty URL turns it off.</summary>
    [HttpPut("organizations/{organizationId:guid}/outbound")]
    [Authorize]
    public async Task<ActionResult> UpdateOutbound(
        Guid organizationId,
        [FromBody] OutboundWebhookRequest? body,
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var result = await _organizationService.UpdateOutboundWebhookAsync(
            organizationId, userId.Value, body?.Url, body?.Secret, ct);
        return result.ToNoContentResult();
    }
}

public record OutboundWebhookRequest(string? Url, string? Secret);
