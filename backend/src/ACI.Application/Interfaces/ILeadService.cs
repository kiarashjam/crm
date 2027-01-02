using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Services;

namespace ACI.Application.Interfaces;

/// <summary>
/// Service for managing leads in the CRM system.
/// </summary>
public interface ILeadService
{
    /// <summary>
    /// Retrieves leads with pagination and optional search.
    /// </summary>
    Task<PagedResult<LeadDto>> GetLeadsPagedAsync(
        Guid userId,
        Guid? organizationId,
        int page = 1,
        int pageSize = 20,
        LeadQueryOptions? options = null,
        CancellationToken ct = default);

    Task<LeadStatsDto> GetStatsAsync(Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// Retrieves all leads for a user within an organization.
    /// </summary>
    Task<IReadOnlyList<LeadDto>> GetLeadsAsync(Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// Leads not converted yet, the caller's own (see WorkScope) or the team's: at most
    /// <paramref name="take"/>, and whether there were more.
    /// </summary>
    Task<(IReadOnlyList<LeadDto> Items, bool More)> GetOpenWorkAsync(Guid userId, Guid? organizationId, bool mineOnly, int take, CancellationToken ct = default);

    /// <summary>
    /// Searches leads by name, email, or company.
    /// </summary>
    Task<IReadOnlyList<LeadDto>> SearchAsync(Guid userId, Guid? organizationId, string query, CancellationToken ct = default, int? take = null);

    /// <summary>
    /// Retrieves a lead by its ID.
    /// </summary>
    Task<Result<LeadDto>> GetByIdAsync(Guid id, Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// Creates a new lead.
    /// </summary>
    Task<Result<LeadDto>> CreateAsync(Guid userId, Guid? organizationId, CreateLeadRequest request, CancellationToken ct = default);

    /// <summary>What creating this lead would lead to, or why it would be refused; nothing is saved.</summary>
    Task<Result<Foreseen>> ForeseeCreateAsync(Guid userId, Guid? organizationId, CreateLeadRequest request, CancellationToken ct = default);

    /// <summary>
    /// Updates an existing lead.
    /// </summary>
    Task<Result<LeadDto>> UpdateAsync(Guid id, Guid userId, Guid? organizationId, UpdateLeadRequest request, CancellationToken ct = default);

    /// <summary>What this edit would lead to, or why it would be refused; nothing is saved.</summary>
    Task<Result<Foreseen>> ForeseeUpdateAsync(Guid id, Guid userId, Guid? organizationId, UpdateLeadRequest request, CancellationToken ct = default);

    /// <summary>
    /// Assigns (or unassigns, when <paramref name="assignedToUserId"/> is null) a lead to an org member.
    /// </summary>
    Task<Result<LeadDto>> AssignAsync(Guid id, Guid userId, Guid? organizationId, Guid? assignedToUserId, CancellationToken ct = default);

    /// <summary>
    /// Records who referred a lead, or clears it when <paramref name="contactId"/> is null.
    /// The contact must be in the same workspace, not archived, and not made from this lead.
    /// </summary>
    Task<Result<LeadDto>> SetReferralAsync(Guid id, Guid userId, Guid? organizationId, Guid? contactId, CancellationToken ct = default);

    /// <summary>
    /// The contact for someone a website says referred a lead: the workspace's contact with that
    /// email, or a new one made for them (a club member referring a friend, say). Null without a
    /// usable email, or when that contact is archived.
    /// </summary>
    Task<Guid?> ReferrerContactAsync(Guid userId, Guid organizationId, string? name, string? email, CancellationToken ct = default);

    /// <summary>Leads a contact referred, newest first.</summary>
    Task<Result<IReadOnlyList<LeadDto>>> GetReferredByContactAsync(Guid contactId, Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// Deletes a lead.
    /// </summary>
    Task<Result> DeleteAsync(Guid id, Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>Keeps one lead and folds a duplicate of it into it.</summary>
    Task<Result> MergeAsync(Guid keepId, Guid dropId, Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// Converts a lead to a contact and/or deal.
    /// </summary>
    Task<Result<ConvertLeadResult>> ConvertAsync(Guid leadId, Guid userId, Guid? organizationId, ConvertLeadRequest request, CancellationToken ct = default);

    /// <summary>
    /// Undoes a conversion: the lead is open again and can be worked and converted again.
    /// Nothing is deleted. The contact and the deal it became stay; the lead keeps its
    /// contact and lets go of the deal and the company.
    /// </summary>
    Task<Result<LeadDto>> UnconvertAsync(Guid leadId, Guid userId, Guid? organizationId, CancellationToken ct = default);
}
