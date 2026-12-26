using System.Linq.Expressions;
using ACI.Application.Common;
using ACI.Application.DTOs;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Repositories;

public sealed class LeadRepository : ILeadRepository
{
    private readonly AppDbContext _db;

    public LeadRepository(AppDbContext db) => _db = db;

    private static IQueryable<Lead> FilterByUserAndOrg(IQueryable<Lead> q, Guid userId, Guid? organizationId) =>
        organizationId == null
            ? q.Where(l => l.UserId == userId && l.OrganizationId == null)
            : q.Where(l => l.OrganizationId == organizationId);

    private static IQueryable<Lead> ApplySearch(IQueryable<Lead> query, string? search, AppDbContext? db = null)
    {
        if (string.IsNullOrWhiteSpace(search)) return query;
        var q = search.Trim().ToLowerInvariant();
        if (db != null)
        {
            // The list's search reaches their custom fields' text and their tags' names too.
            var flexHits = FlexQueryable.SearchHits(db, q);
            return query.Where(l =>
                l.Name.ToLower().Contains(q) ||
                l.Email.ToLower().Contains(q) ||
                (l.Phone != null && l.Phone.Contains(q)) ||
                (l.Company != null && l.Company.Name.ToLower().Contains(q)) ||
                (l.Source != null && l.Source.ToLower().Contains(q)) ||
                (l.City != null && l.City.ToLower().Contains(q)) ||
                (l.ContactPersonName != null && l.ContactPersonName.ToLower().Contains(q)) ||
                (l.ContactPersonEmail != null && l.ContactPersonEmail.ToLower().Contains(q)) ||
                flexHits.Contains(l.Id));
        }
        return query.Where(l =>
            l.Name.ToLower().Contains(q) ||
            l.Email.ToLower().Contains(q) ||
            (l.Phone != null && l.Phone.Contains(q)) ||
            (l.Company != null && l.Company.Name.ToLower().Contains(q)) ||
            (l.Source != null && l.Source.ToLower().Contains(q)) ||
            (l.City != null && l.City.ToLower().Contains(q)) ||
            (l.ContactPersonName != null && l.ContactPersonName.ToLower().Contains(q)) ||
            (l.ContactPersonEmail != null && l.ContactPersonEmail.ToLower().Contains(q)));
    }

    private static IQueryable<Lead> ApplyFilters(IQueryable<Lead> query, LeadQueryOptions? options)
    {
        if (options == null) return query;

        if (!string.IsNullOrWhiteSpace(options.Status) &&
            !string.Equals(options.Status, "all", StringComparison.OrdinalIgnoreCase))
        {
            var status = options.Status.Trim();
            query = query.Where(l => l.Status == status);
        }

        if (!string.IsNullOrWhiteSpace(options.Source) &&
            !string.Equals(options.Source, "all", StringComparison.OrdinalIgnoreCase))
        {
            var source = options.Source.Trim();
            query = query.Where(l => l.Source == source);
        }

        if (options.IsConverted.HasValue)
        {
            query = options.IsConverted.Value
                ? query.Where(l => l.IsConverted)
                : query.Where(l => !l.IsConverted);
        }

        // People or establishments (LeadKinds); anything else is both.
        if (options.Kind?.Trim().ToLowerInvariant() is LeadKinds.Person or LeadKinds.Establishment)
        {
            var kind = options.Kind.Trim().ToLowerInvariant();
            query = query.Where(l => l.Kind == kind);
        }

        return query;
    }

    private static IQueryable<Lead> ApplySort(IQueryable<Lead> query, LeadQueryOptions? options)
    {
        var sortBy = options?.SortBy?.Trim().ToLowerInvariant() ?? "createdat";
        var desc = string.Equals(options?.SortDir?.Trim(), "desc", StringComparison.OrdinalIgnoreCase);

        return sortBy switch
        {
            "email" => desc
                ? query.OrderByDescending(l => l.Email).ThenBy(l => l.Name)
                : query.OrderBy(l => l.Email).ThenBy(l => l.Name),
            "status" => desc
                ? query.OrderByDescending(l => l.Status).ThenBy(l => l.Name)
                : query.OrderBy(l => l.Status).ThenBy(l => l.Name),
            "createdat" => desc
                ? query.OrderByDescending(l => l.CreatedAtUtc).ThenBy(l => l.Name)
                : query.OrderBy(l => l.CreatedAtUtc).ThenBy(l => l.Name),
            _ => desc
                ? query.OrderByDescending(l => l.Name)
                : query.OrderBy(l => l.Name),
        };
    }

    private static IQueryable<Lead> BuildFilteredQuery(
        AppDbContext db,
        Guid userId,
        Guid? organizationId,
        LeadQueryOptions? options,
        FlexPlan plan)
    {
        var filtered = FlexQueryable.Filter(
            ApplyFilters(ApplySearch(FilterByUserAndOrg(db.Leads.AsNoTracking(), userId, organizationId), options?.Search, db), options),
            db, plan);
        // A sort by one of the workspace's own fields, newest first among equals.
        return FlexQueryable.Sort(filtered, db, plan) is { } byField
            ? byField.ThenByDescending(l => l.CreatedAtUtc).ThenBy(l => l.Id)
            : ApplySort(filtered, options);
    }

    public async Task<(IReadOnlyList<Lead> Items, int TotalCount)> GetPagedAsync(
        Guid userId,
        Guid? organizationId,
        int skip,
        int take,
        LeadQueryOptions? options = null,
        CancellationToken ct = default)
    {
        var plan = await FlexQueryable.PlanAsync(_db, RecordTypes.Lead, options?.Flex, ct);
        var query = BuildFilteredQuery(_db, userId, organizationId, options, plan);

        var totalCount = await query.CountAsync(ct);
        var items = await MaterializeListAsync(query.Skip(skip).Take(take), ct);

        return (items, totalCount);
    }

    public async Task<LeadStatsDto> GetStatsAsync(Guid userId, Guid? organizationId, CancellationToken ct = default)
    {
        var query = FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId);
        var oneWeekAgo = DateTime.UtcNow.AddDays(-7);

        // One grouped query instead of eight separate COUNT round-trips.
        // "Qualified or beyond" spans both status vocabularies: the older list
        // used a literal "Qualified", the current one uses Contract Pending /
        // Awaiting Signature / Signed.
        var row = await query
            .GroupBy(_ => 1)
            .Select(g => new
            {
                Total = g.Count(),
                Converted = g.Count(l => l.IsConverted),
                NewLeads = g.Count(l => l.Status == "New"),
                Contacted = g.Count(l =>
                    l.Status == "Contacted" || l.Status == "Attempted Contact" || l.Status == "Connected"),
                Qualified = g.Count(l =>
                    l.Status == "Qualified" || l.Status == "Contract Pending"
                    || l.Status == "Awaiting Signature" || l.Status == "Signed"),
                ThisWeek = g.Count(l => l.CreatedAtUtc >= oneWeekAgo),
                HotLeads = g.Count(l => !l.IsConverted && l.LeadScore >= 70),
            })
            .FirstOrDefaultAsync(ct);

        if (row == null)
            return new LeadStatsDto(0, 0, 0, 0, 0, 0, 0, 0, 0);

        var active = row.Total - row.Converted;
        var conversionRate = row.Total > 0 ? (int)Math.Round((double)row.Converted / row.Total * 100) : 0;
        return new LeadStatsDto(
            row.Total, row.Converted, active, row.NewLeads, row.Contacted, row.Qualified, conversionRate, row.ThisWeek, row.HotLeads);
    }

    public async Task<int> CountAsync(Guid userId, Guid? organizationId, string? search = null, CancellationToken ct = default)
    {
        var query = ApplySearch(FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId), search);
        return await query.CountAsync(ct);
    }

    public async Task<IReadOnlyList<Lead>> GetOpenAsync(Guid userId, Guid? organizationId, bool mineOnly, int take, CancellationToken ct = default)
    {
        var query = FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId).Where(l => !l.IsConverted);
        if (mineOnly) query = query.Where(WorkScope.LeadOf(userId));
        // The ones touched most lately first, so a cut-off list keeps the live ones.
        return await MaterializeListAsync(
            query.OrderByDescending(l => l.UpdatedAtUtc ?? l.CreatedAtUtc).ThenBy(l => l.Id).Take(take), ct);
    }

    public async Task<IReadOnlyList<Lead>> GetWithMeetingInMonthsAsync(Guid userId, Guid? organizationId, IReadOnlyList<string> months, bool mineOnly, int take, CancellationToken ct = default)
    {
        if (months.Count == 0) return Array.Empty<Lead>();
        var query = FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId).Where(MeetingIn(months));
        if (mineOnly) query = query.Where(WorkScope.LeadOf(userId));
        return await query.Include(l => l.AssignedToUser).Include(l => l.User).OrderBy(l => l.Id).Take(take).ToListAsync(ct);
    }

    /// <summary>
    /// The pipeline's meeting date is in one of <paramref name="months"/>, read as text in
    /// SQL: "meetingDate":"2026-11, as this app writes its JSON, or with the spaces other
    /// writers put around the colon. The caller still reads the date itself for its day.
    /// </summary>
    /// <remarks>
    /// The month used to be matched anywhere in the text, so a lead first called or sent
    /// a contract that month got through as well and took a place under the cut; enough
    /// of them pushed real meetings past it, and nothing said so.
    /// </remarks>
    private static Expression<Func<Lead, bool>> MeetingIn(IEnumerable<string> months)
    {
        var lead = Expression.Parameter(typeof(Lead), "l");
        var state = Expression.Property(lead, nameof(Lead.PipelineState));
        var contains = typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;
        Expression? any = null;
        foreach (var month in months)
        {
            foreach (var colon in new[] { ":", ": ", " :", " : " })
            {
                Expression match = Expression.Call(state, contains, Expression.Constant($"\"meetingDate\"{colon}\"{month}"));
                any = any == null ? match : Expression.OrElse(any, match);
            }
        }
        var hasState = Expression.NotEqual(state, Expression.Constant(null, typeof(string)));
        return Expression.Lambda<Func<Lead, bool>>(Expression.AndAlso(hasState, any!), lead);
    }

    public async Task<IReadOnlyList<Lead>> GetByUserIdAsync(Guid userId, Guid? organizationId, CancellationToken ct = default) =>
        await MaterializeListAsync(
            ApplySort(
                ApplySearch(FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId), null),
                new LeadQueryOptions { SortBy = "name", SortDir = "asc" }),
            ct);

    public async Task<IReadOnlyList<Lead>> SearchAsync(Guid userId, Guid? organizationId, string query, CancellationToken ct = default, int? take = null)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            if (take is not > 0)
                return await GetByUserIdAsync(userId, organizationId, ct);
            return await MaterializeListAsync(
                ApplySort(
                    FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId),
                    new LeadQueryOptions { SortBy = "name", SortDir = "asc" })
                .Take(take.Value),
                ct);
        }

        var q = query.Trim().ToLowerInvariant();
        // Their custom fields' text and their tags' names are searched too.
        var flexHits = FlexQueryable.SearchHits(_db, q);
        var filtered = ApplySort(
            FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId)
                .Where(l => l.Name.ToLower().Contains(q) || l.Email.ToLower().Contains(q) ||
                            (l.Phone != null && l.Phone.Contains(q)) ||
                            (l.Company != null && l.Company.Name.ToLower().Contains(q)) ||
                            (l.Source != null && l.Source.ToLower().Contains(q)) ||
                            (l.City != null && l.City.ToLower().Contains(q)) ||
                            (l.ContactPersonName != null && l.ContactPersonName.ToLower().Contains(q)) ||
                            flexHits.Contains(l.Id)),
            new LeadQueryOptions { SortBy = "name", SortDir = "asc" });
        if (take is > 0)
            filtered = filtered.Take(take.Value);
        return await MaterializeListAsync(filtered, ct);
    }

    public async Task<Lead?> GetByIdAsync(Guid id, Guid userId, Guid? organizationId, CancellationToken ct = default)
    {
        var matches = await MaterializeListAsync(
            FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId).Where(l => l.Id == id),
            ct);
        return matches.Count > 0 ? matches[0] : null;
    }

    /// <summary>
    /// Loads lead rows plus company, assignee, and referrer names only.
    /// Avoids joining the full User row (password hash, 2FA secret, and the rest).
    /// </summary>
    private static async Task<List<Lead>> MaterializeListAsync(IQueryable<Lead> query, CancellationToken ct)
    {
        var rows = await query
            .Select(l => new
            {
                Lead = l,
                CompanyName = l.Company != null ? l.Company.Name : null,
                AssigneeName = l.AssignedToUser != null ? l.AssignedToUser.Name : null,
                ReferrerName = l.ReferredByContact != null ? l.ReferredByContact.Name : null,
            })
            .ToListAsync(ct);

        var list = new List<Lead>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Lead.CompanyId is Guid companyId && row.CompanyName != null)
                row.Lead.Company = new Company { Id = companyId, Name = row.CompanyName };
            if (row.Lead.AssignedToUserId is Guid assigneeId && row.AssigneeName != null)
                row.Lead.AssignedToUser = new User { Id = assigneeId, Name = row.AssigneeName };
            if (row.Lead.ReferredByContactId is Guid referrerId && row.ReferrerName != null)
                row.Lead.ReferredByContact = new Contact { Id = referrerId, Name = row.ReferrerName };
            list.Add(row.Lead);
        }
        return list;
    }

    public async Task<Lead> AddAsync(Lead lead, CancellationToken ct = default)
    {
        _db.Leads.Add(lead);
        await _db.SaveChangesAsync(ct);
        return lead;
    }

    public async Task<Lead?> UpdateAsync(Lead lead, Guid userId, Guid? organizationId, CancellationToken ct = default)
    {
        var existing = await FilterByUserAndOrg(_db.Leads, userId, organizationId).FirstOrDefaultAsync(l => l.Id == lead.Id, ct);
        if (existing == null) return null;
        // Callers pass a copy they read earlier, and every field below is copied from it,
        // so the save has to be checked against that read, not this one.
        _db.ExpectVersionOf(existing, lead);
        existing.Name = lead.Name;
        existing.Email = lead.Email;
        existing.Phone = lead.Phone;
        existing.Language = lead.Language;
        existing.CompanyId = lead.CompanyId;
        existing.Source = lead.Source;
        existing.Status = lead.Status;
        existing.LeadSourceId = lead.LeadSourceId;
        existing.LeadStatusId = lead.LeadStatusId;
        existing.LeadScore = lead.LeadScore;
        existing.LastContactedAt = lead.LastContactedAt;
        existing.Description = lead.Description;
        existing.LifecycleStage = lead.LifecycleStage;
        existing.PipelineState = lead.PipelineState;
        existing.IsConverted = lead.IsConverted;
        existing.ConvertedAtUtc = lead.ConvertedAtUtc;
        // Every caller loads the lead, changes it and passes it back, so whatever is
        // not copied here is silently thrown away. These were: a score set by hand was
        // rescored over, a first response never ended the SLA clock, a bulk queue move
        // did nothing, and a converted lead lost its links to what it became.
        existing.JobTitle = lead.JobTitle;
        existing.Country = lead.Country;
        existing.Industry = lead.Industry;
        existing.CompanySize = lead.CompanySize;
        existing.Kind = lead.Kind;
        existing.EstablishmentType = lead.EstablishmentType;
        existing.AddressLine = lead.AddressLine;
        existing.PostalCode = lead.PostalCode;
        existing.City = lead.City;
        existing.Website = lead.Website;
        existing.Seats = lead.Seats;
        existing.ContactPersonName = lead.ContactPersonName;
        existing.ContactPersonRole = lead.ContactPersonRole;
        existing.ContactPersonEmail = lead.ContactPersonEmail;
        existing.ContactPersonPhone = lead.ContactPersonPhone;
        existing.ScoreIsManual = lead.ScoreIsManual;
        existing.FirstResponseAtUtc = lead.FirstResponseAtUtc;
        existing.FirstResponseDueAtUtc = lead.FirstResponseDueAtUtc;
        existing.SlaBreached = lead.SlaBreached;
        existing.QueueId = lead.QueueId;
        existing.TerritoryId = lead.TerritoryId;
        existing.EnrichedDomain = lead.EnrichedDomain;
        existing.ConvertedToContactId = lead.ConvertedToContactId;
        existing.PersonContactRemovedAtUtc = lead.PersonContactRemovedAtUtc;
        existing.ConvertedToDealId = lead.ConvertedToDealId;
        existing.ConvertedToCompanyId = lead.ConvertedToCompanyId;
        existing.UpdatedAtUtc = DateTime.UtcNow;
        existing.UpdatedByUserId = userId;
        await _db.SaveRefusingStaleAsync(ct);
        return existing;
    }

    public async Task<Lead?> AssignAsync(Guid id, Guid userId, Guid? organizationId, Guid? assignedToUserId, CancellationToken ct = default)
    {
        var existing = await FilterByUserAndOrg(_db.Leads, userId, organizationId).FirstOrDefaultAsync(l => l.Id == id, ct);
        if (existing == null) return null;
        existing.AssignedToUserId = assignedToUserId;
        existing.UpdatedAtUtc = DateTime.UtcNow;
        existing.UpdatedByUserId = userId;
        await _db.SaveChangesAsync(ct);
        // Re-read with the assignee navigation so the returned DTO carries the name.
        return await GetByIdAsync(id, userId, organizationId, ct);
    }

    public async Task<Lead?> SetReferralAsync(Guid id, Guid userId, Guid? organizationId, Guid? referredByContactId, CancellationToken ct = default)
    {
        var existing = await FilterByUserAndOrg(_db.Leads, userId, organizationId).FirstOrDefaultAsync(l => l.Id == id, ct);
        if (existing == null) return null;
        existing.ReferredByContactId = referredByContactId;
        existing.UpdatedAtUtc = DateTime.UtcNow;
        existing.UpdatedByUserId = userId;
        await _db.SaveChangesAsync(ct);
        return await GetByIdAsync(id, userId, organizationId, ct);
    }

    public async Task<IReadOnlyList<Lead>> GetReferredByAsync(Guid contactId, Guid userId, Guid? organizationId, CancellationToken ct = default) =>
        await MaterializeListAsync(
            FilterByUserAndOrg(_db.Leads.AsNoTracking(), userId, organizationId)
                .Where(l => l.ReferredByContactId == contactId)
                .OrderByDescending(l => l.CreatedAtUtc),
            ct);

    public async Task<bool> DeleteAsync(Guid id, Guid userId, Guid? organizationId, CancellationToken ct = default)
    {
        var existing = await FilterByUserAndOrg(_db.Leads, userId, organizationId).FirstOrDefaultAsync(l => l.Id == id, ct);
        if (existing == null) return false;
        await _db.TaskItems.Where(t => t.LeadId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.LeadId, (Guid?)null), ct);
        await _db.Activities.Where(a => a.LeadId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.LeadId, (Guid?)null), ct);
        await _db.Contacts.Where(c => c.ConvertedFromLeadId == id)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.ConvertedFromLeadId, (Guid?)null), ct);
        _db.Leads.Remove(existing);
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public Task<bool> MergeIntoAsync(Guid keepId, Guid dropId, Guid userId, Guid? organizationId, CancellationToken ct = default) =>
        RecordMerge.InTransactionAsync(_db, async () =>
        {
            if (keepId == dropId) return false;
            var keep = await FilterByUserAndOrg(_db.Leads, userId, organizationId).FirstOrDefaultAsync(l => l.Id == keepId, ct);
            var drop = await FilterByUserAndOrg(_db.Leads, userId, organizationId).FirstOrDefaultAsync(l => l.Id == dropId, ct);
            if (keep == null || drop == null) return false;

            // Everything that hangs off the lead folded in now hangs off the one kept.
            foreach (var task in await _db.TaskItems.Where(t => t.LeadId == dropId).ToListAsync(ct))
                task.LeadId = keepId;
            foreach (var activity in await _db.Activities.Where(a => a.LeadId == dropId).ToListAsync(ct))
                activity.LeadId = keepId;
            foreach (var change in await _db.LeadStatusEvents.Where(e => e.LeadId == dropId).ToListAsync(ct))
                change.LeadId = keepId;
            foreach (var message in await _db.SentMessages.Where(m => m.LeadId == dropId).ToListAsync(ct))
                message.LeadId = keepId;
            foreach (var message in await _db.OutboundMessages.Where(m => m.LeadId == dropId).ToListAsync(ct))
                message.LeadId = keepId;
            foreach (var contract in await _db.Contracts.Where(c => c.LeadId == dropId).ToListAsync(ct))
            {
                contract.LeadId = keepId;
                // One that names no deal is on the deal its lead became, and stays on it.
                if (keep.ConvertedToDealId != null) contract.DealId ??= drop.ConvertedToDealId;
            }
            // The member the lead became, and the applications it made, came from the person kept.
            foreach (var member in await _db.ClubMembers.Where(m => m.LeadId == dropId).ToListAsync(ct))
                member.LeadId = keepId;
            foreach (var application in await _db.ClubApplications.Where(a => a.LeadId == dropId).ToListAsync(ct))
                application.LeadId = keepId;

            await RecordMerge.MoveEnrollmentsAsync(_db, "lead", keepId, dropId, ct);

            // A lead becomes at most one contact. If both did, the other contact stays,
            // just no longer marked as made from a lead that is gone.
            var keptContact = await _db.Contacts.AnyAsync(c => c.ConvertedFromLeadId == keepId, ct);
            foreach (var contact in await _db.Contacts.Where(c => c.ConvertedFromLeadId == dropId).ToListAsync(ct))
            {
                contact.ConvertedFromLeadId = keptContact ? null : keepId;
                keptContact = true;
            }

            await RecordMerge.MoveDependentsAsync(_db, RecordTypes.Lead, keepId, dropId, ct);

            // The kept lead's own values stay; what it is missing is filled in.
            keep.Phone = RecordMerge.Fill(keep.Phone, drop.Phone);
            keep.Language = RecordMerge.Fill(keep.Language, drop.Language);
            keep.CompanyId ??= drop.CompanyId;
            // Not a referrer that is the person themselves, made from either lead.
            if (keep.ReferredByContactId == null && drop.ReferredByContactId is Guid referrer
                && referrer != keep.ConvertedToContactId
                && !await _db.Contacts.AnyAsync(c => c.Id == referrer && (c.ConvertedFromLeadId == keepId || c.ConvertedFromLeadId == dropId), ct))
                keep.ReferredByContactId = referrer;
            keep.AssignedToUserId ??= drop.AssignedToUserId;
            keep.Source = RecordMerge.Fill(keep.Source, drop.Source);
            keep.LeadSourceId ??= drop.LeadSourceId;
            keep.Description = RecordMerge.Fill(keep.Description, drop.Description);
            keep.LifecycleStage = RecordMerge.Fill(keep.LifecycleStage, drop.LifecycleStage);
            keep.PipelineState = RecordMerge.Fill(keep.PipelineState, drop.PipelineState);
            keep.JobTitle = RecordMerge.Fill(keep.JobTitle, drop.JobTitle);
            keep.Country = RecordMerge.Fill(keep.Country, drop.Country);
            keep.Industry = RecordMerge.Fill(keep.Industry, drop.Industry);
            keep.CompanySize = RecordMerge.Fill(keep.CompanySize, drop.CompanySize);
            keep.EnrichedDomain = RecordMerge.Fill(keep.EnrichedDomain, drop.EnrichedDomain);
            // The same place entered twice: what one knows of it and the other doesn't is kept.
            keep.EstablishmentType = RecordMerge.Fill(keep.EstablishmentType, drop.EstablishmentType);
            keep.AddressLine = RecordMerge.Fill(keep.AddressLine, drop.AddressLine);
            keep.PostalCode = RecordMerge.Fill(keep.PostalCode, drop.PostalCode);
            keep.City = RecordMerge.Fill(keep.City, drop.City);
            keep.Website = RecordMerge.Fill(keep.Website, drop.Website);
            keep.Seats ??= drop.Seats;
            keep.ContactPersonName = RecordMerge.Fill(keep.ContactPersonName, drop.ContactPersonName);
            keep.ContactPersonRole = RecordMerge.Fill(keep.ContactPersonRole, drop.ContactPersonRole);
            keep.ContactPersonEmail = RecordMerge.Fill(keep.ContactPersonEmail, drop.ContactPersonEmail);
            keep.ContactPersonPhone = RecordMerge.Fill(keep.ContactPersonPhone, drop.ContactPersonPhone);
            keep.QueueId ??= drop.QueueId;
            keep.TerritoryId ??= drop.TerritoryId;
            if (keep.LeadScore == null && drop.LeadScore != null)
            {
                keep.LeadScore = drop.LeadScore;
                keep.ScoreIsManual = drop.ScoreIsManual;
            }
            // History adds up: the person first came in at the earlier date, was last
            // spoken to at the later one, and opened every email either record counted.
            keep.CreatedAtUtc = RecordMerge.Earliest(keep.CreatedAtUtc, drop.CreatedAtUtc)!.Value;
            keep.LastContactedAt = RecordMerge.Latest(keep.LastContactedAt, drop.LastContactedAt);
            keep.FirstResponseAtUtc = RecordMerge.Earliest(keep.FirstResponseAtUtc, drop.FirstResponseAtUtc);
            keep.EmailOpenCount += drop.EmailOpenCount;
            if (!keep.IsConverted && drop.IsConverted)
            {
                keep.IsConverted = true;
                keep.ConvertedAtUtc = drop.ConvertedAtUtc;
            }
            keep.ConvertedToDealId ??= drop.ConvertedToDealId;
            keep.ConvertedToCompanyId ??= drop.ConvertedToCompanyId;
            keep.ConvertedToContactId ??= drop.ConvertedToContactId;
            keep.UpdatedAtUtc = DateTime.UtcNow;
            keep.UpdatedByUserId = userId;
            await _db.SaveChangesAsync(ct);

            _db.Leads.Remove(drop);
            await _db.SaveChangesAsync(ct);
            return true;
        }, ct);
}
