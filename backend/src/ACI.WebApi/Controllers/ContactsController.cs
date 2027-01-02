using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Application.Services;
using ACI.WebApi.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ACI.Domain.Common;
using ACI.WebApi.Filters;

namespace ACI.WebApi.Controllers;

/// <summary>
/// Manages contacts in the CRM system.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize]
[Produces("application/json")]
[Requires(MemberPermissions.EditRecords, WritesOnly = true)]
public class ContactsController : ControllerBase
{
    private readonly IContactService _contactService;
    private readonly ICurrentUserService _currentUser;

    /// <summary>
    /// Initializes a new instance of the ContactsController.
    /// </summary>
    public ContactsController(IContactService contactService, ICurrentUserService currentUser, IWorkspaceCsv csv)
    {
        _contactService = contactService;
        _currentUser = currentUser;
        _csv = csv;
    }

    private readonly IWorkspaceCsv _csv;

    /// <summary>
    /// Retrieves contacts with pagination, filters and sorting, all applied to the whole workspace.
    /// </summary>
    /// <param name="page">Page number (1-based). Default is 1.</param>
    /// <param name="pageSize">Number of items per page. Default is 20, max 100.</param>
    /// <param name="search">Optional search query.</param>
    /// <param name="includeArchived">From before <paramref name="status"/>: true is the same as status "all".</param>
    /// <param name="companyId">Only the contacts at this company.</param>
    /// <param name="status">"active" (the default), "archived" or "all".</param>
    /// <param name="hasCompany">True: only contacts at a company. False: only those at none.</param>
    /// <param name="activity">"recent": activity in the last 30 days. "quiet": none in the last 90 days.</param>
    /// <param name="sortBy">name (the default), email, lastActivity or createdAt; or cf:&lt;key&gt; to sort by a custom field.</param>
    /// <param name="sortDir">asc (the default) or desc.</param>
    /// <param name="flex">Tag and custom field conditions: tag, tagMatch, notTag and field (see the README).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A paginated list of contacts.</returns>
    /// <response code="200">Returns the paginated list of contacts.</response>
    /// <response code="401">User is not authenticated.</response>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<ContactDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedResult<ContactDto>>> GetContacts(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? search = null,
        [FromQuery] bool includeArchived = false,
        [FromQuery] Guid? companyId = null,
        [FromQuery] string? status = null,
        [FromQuery] bool? hasCompany = null,
        [FromQuery] string? activity = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDir = null,
        [FromQuery] FlexQueryParams? flex = null,
        CancellationToken ct = default)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();

        pageSize = Math.Clamp(pageSize, 1, 100);

        var result = await _contactService.GetContactsPagedAsync(
            userId.Value,
            _currentUser.CurrentOrganizationId,
            page,
            pageSize,
            Options(search, includeArchived, companyId, status, hasCompany, activity, sortBy, sortDir, flex),
            ct);

        return Ok(result);
    }

    /// <summary>
    /// The figures above the contacts list: how many contacts, with a company, with a phone,
    /// active in the last 30 days, quiet for 90, added in the last 7, and archived.
    /// </summary>
    /// <response code="200">The figures, over the whole workspace.</response>
    [HttpGet("stats")]
    [ProducesResponseType(typeof(ContactStatsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ContactStatsDto>> GetStats(CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        return Ok(await _contactService.GetStatsAsync(userId.Value, _currentUser.CurrentOrganizationId, ct));
    }

    /// <summary>
    /// Every contact the list shows with the same filters and order, as a CSV file. Takes the
    /// list's parameters, less the page. X-Total-Count says how many match, and
    /// X-Exported-Count how many the file holds (at most 50,000).
    /// </summary>
    /// <response code="200">The CSV file.</response>
    [HttpGet("export")]
    [Requires(MemberPermissions.ExportRecords, What = "export contacts")]
    [Produces("text/csv")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult> Export(
        [FromQuery] string? search = null,
        [FromQuery] bool includeArchived = false,
        [FromQuery] Guid? companyId = null,
        [FromQuery] string? status = null,
        [FromQuery] bool? hasCompany = null,
        [FromQuery] string? activity = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] string? sortDir = null,
        [FromQuery] FlexQueryParams? flex = null,
        CancellationToken ct = default)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var file = await _contactService.ExportAsync(
            userId.Value,
            _currentUser.CurrentOrganizationId,
            Options(search, includeArchived, companyId, status, hasCompany, activity, sortBy, sortDir, flex),
            await _csv.SeparatorAsync(_currentUser.CurrentOrganizationId, ct),
            ct);
        Response.Headers["X-Total-Count"] = file.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Response.Headers["X-Exported-Count"] = file.Exported.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return File(file.Content, "text/csv; charset=utf-8", file.FileName);
    }

    private static ContactQueryOptions Options(
        string? search, bool includeArchived, Guid? companyId, string? status, bool? hasCompany, string? activity, string? sortBy, string? sortDir,
        FlexQueryParams? flex) => new()
    {
        // Tags and custom fields, and a sort by a field ("cf:key").
        Flex = (flex ?? new FlexQueryParams()).ToFilter(sortBy, sortDir),
        Search = search,
        // A status, when sent, decides; includeArchived is what older clients send.
        Status = !string.IsNullOrWhiteSpace(status) ? status : includeArchived ? ContactQueryOptions.All : ContactQueryOptions.Active,
        CompanyId = companyId,
        HasCompany = hasCompany,
        Activity = activity,
        SortBy = string.IsNullOrWhiteSpace(sortBy) ? "name" : sortBy,
        SortDir = string.IsNullOrWhiteSpace(sortDir) ? "asc" : sortDir,
    };

    /// <summary>
    /// Retrieves all contacts for the authenticated user (non-paginated, for backward compatibility).
    /// </summary>
    /// <param name="includeArchived">Whether to include archived contacts. Default is false.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A list of contacts.</returns>
    /// <response code="200">Returns the list of contacts.</response>
    /// <response code="401">User is not authenticated.</response>
    [HttpGet("all")]
    [ProducesResponseType(typeof(IReadOnlyList<ContactDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<ContactDto>>> GetAllContacts(
        [FromQuery] bool includeArchived = false, 
        CancellationToken ct = default)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        var list = await _contactService.GetContactsAsync(
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            includeArchived, 
            ct);
        
        return Ok(list);
    }

    /// <summary>
    /// Searches contacts by name, email, or phone (non-paginated, for backward compatibility).
    /// </summary>
    /// <param name="q">The search query.</param>
    /// <param name="includeArchived">Whether to include archived contacts. Default is false.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A list of matching contacts.</returns>
    /// <response code="200">Returns the list of matching contacts.</response>
    /// <response code="401">User is not authenticated.</response>
    [HttpGet("search")]
    [ProducesResponseType(typeof(IReadOnlyList<ContactDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<IReadOnlyList<ContactDto>>> Search(
        [FromQuery] string q, 
        [FromQuery] bool includeArchived = false, 
        CancellationToken ct = default)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        var list = await _contactService.SearchAsync(
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            q ?? "", 
            includeArchived, 
            ct);
        
        return Ok(list);
    }

    /// <summary>
    /// Retrieves a specific contact by ID.
    /// </summary>
    /// <param name="id">The contact ID.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The contact if found.</returns>
    /// <response code="200">Returns the contact.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="404">Contact not found.</response>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(ContactDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ContactDto>> GetById(Guid id, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        var result = await _contactService.GetByIdAsync(
            id, 
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            ct);
        
        if (result.IsSuccess) Response.SetETag(result.Value.Version);
        return result.ToActionResult();
    }

    /// <summary>People who look like this contact, with a field-by-field comparison.</summary>
    [HttpGet("{id:guid}/lookalikes")]
    public async Task<ActionResult<IReadOnlyList<ContactLookalikeDto>>> Lookalikes(Guid id, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var list = await _contactService.FindLookalikesAsync(id, userId.Value, _currentUser.CurrentOrganizationId, ct);
        return Ok(list);
    }

    /// <summary>Leads this contact referred, newest first.</summary>
    /// <response code="200">The referred leads. Empty when the contact referred nobody.</response>
    /// <response code="404">Contact not found.</response>
    [HttpGet("{id:guid}/referred-leads")]
    [ProducesResponseType(typeof(IReadOnlyList<LeadDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<IReadOnlyList<LeadDto>>> ReferredLeads(
        Guid id,
        [FromServices] ILeadService leadService,
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var result = await leadService.GetReferredByContactAsync(id, userId.Value, _currentUser.CurrentOrganizationId, ct);
        return result.ToActionResult();
    }

    /// <summary>Keeps this contact and folds the other person into it.</summary>
    [Requires(MemberPermissions.DeleteRecords)]
    [HttpPost("{id:guid}/merge")]
    public async Task<ActionResult> Merge(Guid id, [FromBody] MergeContactsRequest request, CancellationToken ct)
    {
        if (request == null || request.OtherContactId == Guid.Empty)
            return BadRequest();
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        var result = await _contactService.MergeAsync(id, request.OtherContactId, userId.Value, _currentUser.CurrentOrganizationId, ct);
        return result.ToNoContentResult();
    }

    /// <summary>
    /// Creates a new contact.
    /// </summary>
    /// <param name="request">The contact creation request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The created contact.</returns>
    /// <response code="200">Contact created successfully.</response>
    /// <response code="400">Invalid request data.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="409">A contact with this email already exists.</response>
    [HttpPost]
    [ProducesResponseType(typeof(ContactDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ContactDto>> Create(
        [FromBody] CreateContactRequest request, 
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        var result = await _contactService.CreateAsync(
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            request, 
            ct);
        
        return result.ToActionResult();
    }

    /// <summary>
    /// Updates an existing contact.
    /// </summary>
    /// <param name="id">The contact ID to update.</param>
    /// <param name="request">The contact update request.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The updated contact.</returns>
    /// <response code="200">Contact updated successfully.</response>
    /// <response code="400">Invalid request data.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="404">Contact not found.</response>
    /// <response code="409">A contact with this email already exists, or someone saved the contact after the version this edit sends (in <c>version</c> or If-Match).</response>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(ContactDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ContactDto>> Update(
        Guid id, 
        [FromBody] UpdateContactRequest request, 
        CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        if (AssistantSession.Of(User) != null && request.NotForClaude() is { } inTheApp) return inTheApp.ToProblemResult();

        // The version the edit was made from, from the body or from If-Match.
        var (version, versionError) = Request.ExpectedVersion(request.Version);
        if (versionError != null) return versionError.ToProblemResult();

        var result = await _contactService.UpdateAsync(
            id, 
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            request with { Version = version }, 
            ct);

        if (result.IsSuccess) Response.SetETag(result.Value.Version);
        return result.ToActionResult();
    }

    /// <summary>
    /// Deletes a contact.
    /// </summary>
    /// <param name="id">The contact ID to delete.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>No content on success.</returns>
    /// <response code="204">Contact deleted successfully.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="404">Contact not found.</response>
    [Requires(MemberPermissions.DeleteRecords)]
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Delete(Guid id, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        var result = await _contactService.DeleteAsync(
            id, 
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            ct);
        
        return result.ToNoContentResult();
    }

    /// <summary>
    /// Archives a contact (soft delete).
    /// </summary>
    /// <param name="id">The contact ID to archive.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>No content on success.</returns>
    /// <response code="204">Contact archived successfully.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="404">Contact not found.</response>
    [HttpPost("{id:guid}/archive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Archive(Guid id, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        var result = await _contactService.ArchiveAsync(
            id, 
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            ct);
        
        return result.ToNoContentResult();
    }

    /// <summary>
    /// Unarchives a contact.
    /// </summary>
    /// <param name="id">The contact ID to unarchive.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>No content on success.</returns>
    /// <response code="204">Contact unarchived successfully.</response>
    /// <response code="401">User is not authenticated.</response>
    /// <response code="404">Contact not found.</response>
    [HttpPost("{id:guid}/unarchive")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult> Unarchive(Guid id, CancellationToken ct)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        var result = await _contactService.UnarchiveAsync(
            id, 
            userId.Value, 
            _currentUser.CurrentOrganizationId, 
            ct);
        
        return result.ToNoContentResult();
    }

    /// <summary>
    /// Checks if an email address is already used by another contact.
    /// </summary>
    /// <param name="email">The email address to check.</param>
    /// <param name="excludeId">Optional contact ID to exclude from the check.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Whether the email exists.</returns>
    /// <response code="200">Returns whether the email exists.</response>
    /// <response code="400">Email is required.</response>
    /// <response code="401">User is not authenticated.</response>
    [HttpGet("check-email")]
    [ProducesResponseType(typeof(object), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<object>> CheckEmail(
        [FromQuery] string email, 
        [FromQuery] Guid? excludeId = null, 
        CancellationToken ct = default)
    {
        var userId = _currentUser.UserId;
        if (userId == null) return Unauthorized();
        
        if (string.IsNullOrWhiteSpace(email))
        {
            return Problem(
                detail: "Email is required.",
                statusCode: StatusCodes.Status400BadRequest,
                title: "Bad Request");
        }
        
        var exists = await _contactService.EmailExistsAsync(
            email.Trim(),
            userId.Value,
            _currentUser.CurrentOrganizationId,
            excludeId, 
            ct);
        
        return Ok(new { exists });
    }
}
