using System.Collections.Concurrent;
using System.Data.Common;
using System.Runtime.CompilerServices;
using ACI.Domain.Entities;
using Assistant.Search;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;

namespace ACI.Infrastructure.Services.Assistant;

/// <summary>What a workspace's records said when they were read, ready to be searched.</summary>
/// <param name="Texts">Only what people wrote: the leads their message, and the team or they themselves the entries. Few questions are about it, so it is made for the first of them.</param>
/// <param name="OpenDeals">The deals that were not private then.</param>
/// <param name="Addresses">The e-mail address of each colleague, by their id. The index has them twice: with it and without.</param>
/// <param name="Left">What deleted private deals left behind: nothing but the record itself says any more who may see it.</param>
public sealed record SearchCopy(SearchIndex Index, Lazy<SearchIndex> Texts, IReadOnlySet<string> OpenDeals, IReadOnlyDictionary<string, string> Addresses, IReadOnlyList<Guid>? Left = null);

/// <summary>
/// Keeps each workspace's copy for a minute, so that only the first of several questions reads
/// the database. A save throws it away (<see cref="SearchFreshness"/>); on another server it can
/// be a minute old.
/// </summary>
public sealed class SearchMemory
{
    private static readonly TimeSpan Kept = TimeSpan.FromMinutes(1);

    private readonly IMemoryCache _cache;
    private readonly ConcurrentDictionary<Guid, Workspace> _workspaces = new();

    public SearchMemory(IMemoryCache cache) => _cache = cache;

    private sealed class Workspace
    {
        public readonly SemaphoreSlim Reading = new(1);
        public int Saves;
    }

    private static object Key(Guid organizationId, bool sales) => (typeof(SearchMemory), organizationId, sales);

    /// <param name="sales">Whether the Sales module is on: with it off, the copy names no lead and no deal.</param>
    public async Task<SearchCopy> GetAsync(Guid organizationId, bool sales, Func<Task<SearchCopy>> readAsync, CancellationToken ct)
    {
        var key = Key(organizationId, sales);
        if (_cache.TryGetValue(key, out SearchCopy? kept)) return kept!;
        var workspace = _workspaces.GetOrAdd(organizationId, _ => new Workspace());
        // Two questions at once read once.
        await workspace.Reading.WaitAsync(ct);
        try
        {
            if (_cache.TryGetValue(key, out kept)) return kept!;
            var saves = Volatile.Read(ref workspace.Saves);
            var copy = await readAsync();
            // Something saved while it was being read may be missing in it: good for this question, not to be kept.
            lock (workspace)
                if (workspace.Saves == saves) _cache.Set(key, copy, Kept);
            return copy;
        }
        finally
        {
            workspace.Reading.Release();
        }
    }

    public void Forget(Guid organizationId)
    {
        if (!_workspaces.TryGetValue(organizationId, out var workspace)) return;
        lock (workspace)
        {
            workspace.Saves++;
            _cache.Remove(Key(organizationId, true));
            _cache.Remove(Key(organizationId, false));
        }
    }
}

/// <summary>
/// Makes <see cref="SearchMemory"/> forget a workspace when something that can be found is saved
/// in it, so that what was just written is found, and what was just deleted is not.
/// </summary>
/// <remarks>
/// A save inside a transaction is seen by others only when that is committed, so it forgets then
/// too. The few places that write these tables without a save (ExecuteUpdate) save right after, or
/// fill a workspace that was just made.
/// </remarks>
public sealed class SearchFreshness : SaveChangesInterceptor, IDbTransactionInterceptor
{
    /// <summary>What <see cref="AssistantSearch"/> reads.</summary>
    private static readonly HashSet<Type> Searched =
    [
        typeof(Company), typeof(Contact), typeof(Lead), typeof(Deal), typeof(Activity), typeof(MeetingBooking), typeof(TaskItem), typeof(Contract), typeof(Tag), typeof(RecordTag), typeof(CustomFieldDefinition), typeof(CustomFieldEntry),
        typeof(ClubMember), typeof(ClubApplication), typeof(ClubEvent), typeof(ClubEventRegistration), typeof(ClubPrivateEvent), typeof(ClubPrivateEventGuest), typeof(ClubReservation), typeof(ClubResource),
        typeof(OrganizationMember), typeof(SalesTeam),
    ];

    private readonly SearchMemory _memory;
    private readonly ConditionalWeakTable<DbContext, HashSet<Guid>> _touched = [];

    public SearchFreshness(SearchMemory memory) => _memory = memory;

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Note(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
        new(SavingChanges(eventData, result));

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Forget(eventData.Context, last: eventData.Context?.Database.CurrentTransaction == null);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default) =>
        new(SavedChanges(eventData, result));

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Forget(eventData.Context, last: true);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        TransactionCommitted(transaction, eventData);
        return Task.CompletedTask;
    }

    /// <summary>Which workspaces a save is about, while its rows still say what they are.</summary>
    private void Note(DbContext? context)
    {
        if (context == null) return;
        foreach (var row in context.ChangeTracker.Entries())
            if (row.State is EntityState.Added or EntityState.Modified or EntityState.Deleted && Searched.Contains(row.Metadata.ClrType)
                && row.Property(nameof(Lead.OrganizationId)).CurrentValue is Guid organizationId)
                _touched.GetOrCreateValue(context).Add(organizationId);
    }

    private void Forget(DbContext? context, bool last)
    {
        if (context == null || !_touched.TryGetValue(context, out var organizations)) return;
        foreach (var organizationId in organizations) _memory.Forget(organizationId);
        if (last) organizations.Clear();
    }
}
