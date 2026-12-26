using ACI.Application.Common.I18n;
using ACI.Application.Interfaces;
using ACI.Domain.Entities;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Repositories;

/// <inheritdoc />
public class ContractRepository : IContractRepository
{
    private readonly AppDbContext _db;

    public ContractRepository(AppDbContext db) => _db = db;

    public async Task<Contract?> GetByIdAsync(Guid id, Guid userId, Guid organizationId, CancellationToken ct = default)
        // Organisation and deal are part of the predicate, not checked afterwards: a
        // contract in another organisation, or on a private deal this person may not
        // see, must be indistinguishable from one that does not exist.
        => await _db.Contracts.VisibleTo(_db, userId, organizationId)
            .FirstOrDefaultAsync(c => c.Id == id, ct);

    public async Task<IReadOnlyList<Contract>> GetForLeadAsync(
        Guid leadId, Guid userId, Guid organizationId, CancellationToken ct = default)
        => await _db.Contracts.VisibleTo(_db, userId, organizationId)
            .Where(c => c.LeadId == leadId)
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Contract>> GetForDealAsync(
        Guid dealId, Guid userId, Guid organizationId, CancellationToken ct = default)
    {
        var leads = _db.Leads.Where(l => l.OrganizationId == organizationId && l.ConvertedToDealId == dealId).Select(l => (Guid?)l.Id);
        return await _db.Contracts.VisibleTo(_db, userId, organizationId)
            .Where(c => c.DealId == dealId || (c.DealId == null && leads.Contains(c.LeadId)))
            .OrderByDescending(c => c.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task<Guid?> LeadOfDealAsync(Guid dealId, Guid organizationId, CancellationToken ct = default) =>
        await _db.Leads.Where(l => l.OrganizationId == organizationId && l.ConvertedToDealId == dealId)
            .OrderByDescending(l => l.UpdatedAtUtc ?? l.CreatedAtUtc)
            .Select(l => (Guid?)l.Id)
            .FirstOrDefaultAsync(ct);

    public async Task<Guid?> DealOfLeadAsync(Guid leadId, Guid organizationId, CancellationToken ct = default) =>
        await _db.Leads.Where(l => l.Id == leadId && l.OrganizationId == organizationId)
            .Select(l => l.ConvertedToDealId)
            .FirstOrDefaultAsync(ct);

    public async Task<string> LanguageOfAsync(Contract contract, CancellationToken ct = default)
    {
        var (org, leadId) = (contract.OrganizationId, contract.LeadId);
        var lead = leadId != null
            ? await _db.Leads.Where(l => l.Id == leadId && l.OrganizationId == org)
                .Select(l => new { l.Language, l.ConvertedToDealId }).FirstOrDefaultAsync(ct)
            : null;
        if (AppLanguages.Normalise(lead?.Language) is { } own) return own;

        // The member the person became: the one the deal brought in (the contract's, or the one
        // its lead became), the one who came in as its lead, or the deal's contact as a member.
        var dealId = contract.DealId ?? lead?.ConvertedToDealId;
        var contactId = dealId == null ? null
            : await _db.Deals.Where(d => d.Id == dealId && d.OrganizationId == org).Select(d => d.ContactId).FirstOrDefaultAsync(ct);
        string? member = null;
        if (dealId != null || leadId != null)
        {
            member = await _db.ClubMembers
                .Where(m => m.OrganizationId == org && m.ErasedAtUtc == null && m.PreferredLanguage != null
                    && ((dealId != null && m.DealId == dealId)
                        || (leadId != null && m.LeadId == leadId)
                        || (contactId != null && m.ContactId == contactId)))
                .OrderBy(m => m.JoinedAtUtc)
                .Select(m => m.PreferredLanguage)
                .FirstOrDefaultAsync(ct);
        }
        if (AppLanguages.Normalise(member) is { } members) return members;

        var workspace = await _db.OnboardingSettings.Where(s => s.OrganizationId == org)
            .Select(s => s.DefaultLanguage).FirstOrDefaultAsync(ct);
        return AppLanguages.ForContract(lead?.Language, member, workspace);
    }

    public async Task<Contract?> GetBySigningTokenHashAsync(string tokenHash, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tokenHash)) return null;
        // No organisation filter, by design: the counterparty has no account and no
        // organisation. The token IS the authorisation, which is why only its hash
        // is stored and why a void clears it. So the workspace filters are set aside
        // too: the request acts for the contract's workspace once it has it.
        return await _db.Contracts.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.SigningTokenHash == tokenHash, ct);
    }

    public async Task<Contract> AddAsync(Contract contract, CancellationToken ct = default)
    {
        _db.Contracts.Add(contract);
        await _db.SaveChangesAsync(ct);
        return contract;
    }

    /// <summary>
    /// Saves a contract, refusing the save if the row has moved underneath us.
    /// </summary>
    /// <remarks>
    /// Returns false rather than throwing, because a lost race is a NORMAL outcome
    /// here: two people can hold the same signing link, and a CRM user can void a
    /// contract in the instant somebody signs it. The caller re-reads and lets the
    /// state machine give its usual answer.
    ///
    /// <c>Update</c> marks every property modified, so a stale save writes the whole
    /// snapshot back — which is how a sign racing a void reinstated the signing
    /// token the void had just nulled. The concurrency token is what turns that into
    /// a refusal.
    /// </remarks>
    public async Task<bool> UpdateAsync(Contract contract, CancellationToken ct = default)
    {
        _db.Contracts.Update(contract);
        try
        {
            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            // Detach so the caller's next read comes from the database rather than
            // from this context's now-wrong snapshot.
            _db.Entry(contract).State = EntityState.Detached;
            return false;
        }
    }

    public async Task AddEventAsync(ContractEvent auditEvent, CancellationToken ct = default)
    {
        // Append only. Nothing in this repository updates or deletes an event,
        // because an audit trail that can be edited is not one.
        _db.ContractEvents.Add(auditEvent);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<ContractEvent>> GetEventsAsync(Guid contractId, CancellationToken ct = default)
        => await _db.ContractEvents
            .Where(e => e.ContractId == contractId)
            .OrderBy(e => e.AtUtc)
            .ToListAsync(ct);
}
