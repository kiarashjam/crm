using ACI.Application.Common;
using ACI.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ACI.Infrastructure.Repositories;

/// <summary>
/// Whether a person has asked not to be contacted, read the same way by every place
/// that sends: sequences, automations and the composer.
/// </summary>
/// <remarks>
/// The flag is kept on contacts. A lead has none of its own, so it used to be
/// reachable whatever its person said: ticking Do Not Contact on the contact made
/// for a lead left the lead's sequence and the "new lead" email going. A lead now
/// counts as do not contact through its person contact, and any record counts
/// through any contact in the workspace with the same address, because the "stop"
/// belongs to the person, not to one of their records. Archived contacts count:
/// archiving a record does not take a "stop" back.
/// </remarks>
internal static class DoNotContactRules
{
    public static string Normalize(string? email) => (email ?? "").Trim().ToLowerInvariant();

    /// <summary>A do-not-contact contact in this workspace has this address.</summary>
    public static Task<bool> AddressAsync(AppDbContext db, Guid? organizationId, string? email, CancellationToken ct)
    {
        var address = Normalize(email);
        if (address.Length == 0) return Task.FromResult(false);
        return db.Contacts.AnyAsync(c => c.OrganizationId == organizationId && c.DoNotContact && c.Email.Trim().ToLower() == address, ct);
    }

    /// <summary>The lead's person contact is do not contact, or another contact with its address is.</summary>
    public static async Task<bool> LeadAsync(AppDbContext db, Guid? organizationId, Guid leadId, CancellationToken ct) =>
        (await LeadsAsync(db, organizationId, [leadId], ct)).Count > 0;

    /// <summary>Which of these leads that is so for.</summary>
    public static async Task<HashSet<Guid>> LeadsAsync(AppDbContext db, Guid? organizationId, IReadOnlyCollection<Guid> leadIds, CancellationToken ct)
    {
        var leads = (await db.Leads.AsNoTracking()
            .Where(l => l.OrganizationId == organizationId && leadIds.Contains(l.Id))
            .Select(l => new { l.Id, l.ConvertedToContactId, l.Kind, l.Email, l.ContactPersonEmail })
            .ToListAsync(ct))
            .Select(l => (l.Id, PersonId: l.ConvertedToContactId, Address: Normalize(LeadKindRules.EmailOf(l.Kind, l.Email, l.ContactPersonEmail)))).ToList();
        var personIds = leads.Select(l => l.PersonId).OfType<Guid>().ToList();
        var addresses = leads.Select(l => l.Address).Where(a => a.Length > 0).Distinct().ToList();
        var stops = db.Contacts.AsNoTracking().Where(c => c.OrganizationId == organizationId && c.DoNotContact);
        // Of many leads every one of them is read: SQL Server would go through the three lists again for each.
        if (leadIds.Count <= 100)
            stops = stops.Where(c => personIds.Contains(c.Id)
                || (c.ConvertedFromLeadId != null && leadIds.Contains(c.ConvertedFromLeadId.Value))
                || addresses.Contains(c.Email.Trim().ToLower()));
        var stopped = await stops.Select(c => new { c.Id, c.ConvertedFromLeadId, c.Email }).ToListAsync(ct);
        var (people, from, stoppedAddresses) = (stopped.Select(c => c.Id).ToHashSet(), stopped.Select(c => c.ConvertedFromLeadId).OfType<Guid>().ToHashSet(), stopped.Select(c => Normalize(c.Email)).ToHashSet());
        return leads.Where(l => (l.PersonId is Guid person && people.Contains(person)) || from.Contains(l.Id) || (l.Address.Length > 0 && stoppedAddresses.Contains(l.Address)))
            .Select(l => l.Id).ToHashSet();
    }

    /// <summary>Which of these contacts are do not contact, or share the address of one that is.</summary>
    public static async Task<HashSet<Guid>> ContactsAsync(AppDbContext db, Guid? organizationId, IReadOnlyCollection<Guid> contactIds, CancellationToken ct)
    {
        var contacts = db.Contacts.AsNoTracking().Where(c => c.OrganizationId == organizationId);
        return (await contacts.Where(c => contactIds.Contains(c.Id) && (c.DoNotContact || (c.Email.Trim() != "" && contacts.Any(x => x.DoNotContact && x.Email.Trim().ToLower() == c.Email.Trim().ToLower()))))
            .Select(c => c.Id).ToListAsync(ct)).ToHashSet();
    }
}
