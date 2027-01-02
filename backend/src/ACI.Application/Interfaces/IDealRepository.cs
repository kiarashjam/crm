using ACI.Domain.Entities;

namespace ACI.Application.Interfaces;

// IDealRepository.cs

public interface IDealRepository
{
    // Paginated methods
    Task<(IReadOnlyList<Deal> Items, int TotalCount)> GetPagedAsync(
        Guid userId, 
        Guid? organizationId, 
        int skip, 
        int take, 
        string? search = null,
        Guid? companyId = null,
        Guid? contactId = null,
        CancellationToken ct = default);
    
    Task<int> CountAsync(Guid userId, Guid? organizationId, string? search = null, CancellationToken ct = default);
    
    // Non-paginated methods (for backward compatibility)
    Task<IReadOnlyList<Deal>> GetByUserIdAsync(Guid userId, Guid? organizationId, CancellationToken ct = default);
    /// <summary>
    /// Deals still owing something, the person's own (see WorkScope) or the whole team's:
    /// open ones, and lost ones with no reason recorded. Soonest to close first, at most
    /// <paramref name="take"/>.
    /// </summary>
    Task<IReadOnlyList<Deal>> GetOpenAsync(Guid userId, Guid? organizationId, bool mineOnly, int take, CancellationToken ct = default);
    Task<IReadOnlyList<Deal>> SearchAsync(Guid userId, Guid? organizationId, string query, CancellationToken ct = default, int? take = null);
    
    // Single item methods
    /// <summary>Whether this is a private deal that this person may not see. One that is gone is not.</summary>
    Task<bool> IsHiddenAsync(Guid id, Guid userId, Guid? organizationId, CancellationToken ct = default);

    Task<Deal?> GetByIdAsync(Guid id, Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// Whether this person sees the deal as it is given here, with changes that are not saved: by the rule through
    /// which every deal is read (DealVisibility).
    /// </summary>
    bool WouldSee(Deal deal, Guid userId, Guid? organizationId);
    
    // CRUD methods
    Task<Deal> AddAsync(Deal deal, CancellationToken ct = default);
    Task<Deal?> UpdateAsync(Deal deal, Guid userId, Guid? organizationId, CancellationToken ct = default);
    Task<bool> DeleteAsync(Guid id, Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// Folds <paramref name="dropId"/> into <paramref name="keepId"/>: its tasks, activities,
    /// stage history, line items, messages, contracts, files and custom field values move
    /// to the deal kept, the kept deal's empty fields are filled from it, and it is deleted.
    /// False when either deal is not one this person can see, or they are the same deal.
    /// </summary>
    Task<bool> MergeIntoAsync(Guid keepId, Guid dropId, Guid userId, Guid? organizationId, CancellationToken ct = default);
    
    /// <summary>
    /// The deal's stage history, newest first, with who made each change. Empty when the
    /// deal is not one this person can see. Written with the deal itself (DealStageMoves).
    /// </summary>
    Task<IReadOnlyList<DealStageChange>> GetStageChangesAsync(Guid dealId, Guid userId, Guid? organizationId, CancellationToken ct = default);

    /// <summary>
    /// For these deals, of those this person can see: when each came into the stage it is
    /// in (null when no history says), and when it last moved stage.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, DealPaceInfo>> GetPaceAsync(Guid userId, Guid? organizationId, IEnumerable<Guid> dealIds, CancellationToken ct = default);
}

/// <summary>When a deal came into its stage, and when it last moved, from its stage history.</summary>
public sealed record DealPaceInfo(DateTime? StageEnteredAtUtc, DateTime? LastMoveAtUtc);
